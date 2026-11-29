# Third-party code and credits

SatelliteOverlay contains code adapted from the MIT-licensed mods below; their notices follow. It also needs two mods it does not include: Satellite and WebOverlay.

## Adapted code

| Project | Author | What came from it | Where |
|---|---|---|---|
| [ModProfiler](https://github.com/maschine34675/ModProfiler) | maschine | The game input block while a web page is used (a prefix on EFT's `InputManager` delivery method), the cursor request through EFT's input tree, and the probe that finds the game's window. | `Client/Controls/GameInputBlocker.cs`, `Client/Controls/CursorRequest.cs`, `Client/Controls/ForegroundProbe.cs` |
| [TSD Technologies](https://github.com/NomadTribals/TSD-Technologies) | nomadtribals | The design of a loopback proxy that brings Satellite's page into WebOverlay (its `SatelliteBridge`), and the minimap visibility conditions (its `MinimapVisibility`). | `Client/Proxy/SatelliteProxy.cs`, `Client/Game/RaidState.cs` |
| [DynamicMaps](https://github.com/acidphantasm/SPT-DynamicMaps) | Michael P. Starkweather (mpstark), maintained by acidphantasm | The raid start and end hooks on `GameWorld`. | `Client/Game/RaidState.cs` |

## Not included, needed to run

- **[Satellite](https://github.com/mrfums/satellite)** by Fums, under Creative Commons Attribution-NonCommercial 4.0 International (CC BY-NC 4.0). *Map scans by Fums (Satellite), CC BY-NC 4.0.* SatelliteOverlay shows the Satellite page served by your own SPT server. While it shows it, it adds its own CSS and scripts to the page: the minimap hides everything but the map and sets its zoom, and the flyout takes its own key and Esc. Satellite's files are neither changed nor redistributed.
- **[Anvil-WebOverlay](https://github.com/maschine34675/WebOverlay)** by maschine, MIT. The library that draws the overlays; installed separately.

## Licence notices

The three adapted projects are under the MIT License:

- ModProfiler: Copyright (c) 2026 maschine
- TSD Technologies: Copyright (c) 2026 nomadtribals
- DynamicMaps: Copyright (c) 2025 Michael P. Starkweather

```
MIT License

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```
