// SatelliteOverlay: what both adapters share, injected by the mod's proxy ahead of Satellite's own scripts.
// Satellite draws in one requestAnimationFrame loop; wrapping requestAnimationFrame before its script loads lets the
// mod set how often that loop runs: a few times a second while the overlay is out of sight (parked), so it opens on
// a current picture, or not at all; and at most the minimap's frame rate cap while it is shown.
(() => {
  'use strict';
  const cfg = window.SatelliteOverlay || {};
  // the gap between two frames while parked, in ms; Infinity: none at all
  const gapFor = (fps) => (+fps > 0 ? 1000 / +fps : Infinity);
  let parked = false;
  let parkedGap = gapFor(cfg.hiddenFps === undefined ? 4 : cfg.hiddenFps);
  let liveGap = 0;
  let openFrame = -1e9;
  let frames = 0, parkedFrames = 0;
  const raf = window.requestAnimationFrame.bind(window);
  const caf = window.cancelAnimationFrame.bind(window);
  // id -> { tick, handle, timer }: a frame asked for, waiting for the browser's frame or for a timer
  const pending = new Map();
  let nextId = 1;
  // A long wait is a timer, so a parked page isn't woken every frame of the screen only to wait on; a wait for no
  // frames at all is neither, until the page is shown again.
  function wait(entry, ms) {
    entry.handle = 0;
    entry.timer = 0;
    if (ms === Infinity) return;
    if (ms > 50) entry.timer = setTimeout(() => { entry.timer = 0; entry.handle = raf(entry.tick); }, ms - 20);
    else entry.handle = raf(entry.tick);
  }
  window.requestAnimationFrame = (callback) => {
    const id = nextId++;
    const entry = { tick: null, handle: 0, timer: 0 };
    entry.tick = (t) => {
      entry.handle = 0;
      if (!pending.has(id)) return;
      if (t !== openFrame) {
        const gap = parked ? parkedGap : liveGap;
        // (a tenth below the gap: frames arrive with jitter, and a frame a hair early would halve the rate)
        if (gap > 0 && t - openFrame < gap * 0.9) { wait(entry, gap === Infinity ? gap : gap * 0.9 - (t - openFrame)); return; }
        // every callback of an open frame runs; the frames between are skipped
        openFrame = t;
        if (parked) parkedFrames++; else frames++;
      }
      pending.delete(id);
      callback(t);
    };
    pending.set(id, entry);
    entry.handle = raf(entry.tick);
    return id;
  };
  window.cancelAnimationFrame = (id) => {
    const entry = pending.get(id);
    if (!entry) return;
    if (entry.handle) caf(entry.handle);
    if (entry.timer) clearTimeout(entry.timer);
    pending.delete(id);
  };
  // the pace changed: whatever waits asks again at once, and waits anew by the new pace
  function repace() {
    for (const entry of pending.values()) {
      if (entry.handle) continue;
      if (entry.timer) clearTimeout(entry.timer);
      entry.timer = 0;
      entry.handle = raf(entry.tick);
    }
  }

  // ---- map tiles: decoded before they're drawn ----------------------------------------------------------------------
  // Satellite marks its map tiles decoding="async", which lets the browser draw a frame before a tile's picture is
  // unpacked for the new zoom: the tile is left out (black) for that frame. Over the game the graphics card is busy and
  // the browser falls behind, so fast pans and zooms showed black patches. "sync" draws the tile once it's ready, and
  // the frame waits for it, which feels slower: the mod's setting, off unless the player turns it on.
  let syncTiles = cfg.syncTiles === true;
  const decoding = Object.getOwnPropertyDescriptor(HTMLImageElement.prototype, 'decoding');
  const asked = new WeakMap();
  if (decoding && decoding.set) {
    Object.defineProperty(HTMLImageElement.prototype, 'decoding', {
      configurable: true,
      enumerable: decoding.enumerable,
      get() { return decoding.get.call(this); },
      set(value) {
        asked.set(this, value);
        decoding.set.call(this, syncTiles && String(value) === 'async' ? 'sync' : value);
      },
    });
  }
  function setSyncTiles(on) {
    syncTiles = !!on;
    if (!decoding || !decoding.set) return;
    for (const img of document.images) {
      if (asked.get(img) === 'async') decoding.set.call(img, syncTiles ? 'sync' : 'async');
    }
  }

  // WebOverlay's window.overlay belongs to the overlay's own document. The flyout shows Satellite in an iframe of the
  // mod's flyout.html (the same origin), so there it is the top document's.
  let ov = window.overlay;
  try { if (window.top !== window && window.top.overlay) ov = window.top.overlay; } catch (e) { /* not ours: keep our own */ }
  // Handlers on the top document's overlay outlive this page: Satellite reloads itself (a preset, the language, an
  // import), and the handlers of the page before would go on running and keep it alive. Each is let go as it leaves.
  const ours = [];
  const on = (channel, fn) => {
    if (!ov || !ov.on) return;
    ov.on(channel, fn);
    ours.push([channel, fn]);
  };
  window.addEventListener('pagehide', () => {
    if (ov && ov.off) for (const [channel, fn] of ours.splice(0)) ov.off(channel, fn);
    if (ov && ov.onRequest) ov.onRequest('stats', null);
  });

  // the mod's own object; window.overlay is the library's
  window.SatelliteOverlayKit = {
    overlay: ov,
    on,
    setParked(value) {
      const was = parked;
      parked = !!value;
      if (was !== parked) repace();
    },
    get parked() { return parked; },
    // at most this many frames a second while shown; 0 for every frame
    setFrameCap(fps) { liveGap = fps > 0 ? 1000 / fps : 0; repace(); },
    // frames a second while parked; 0 for none
    setHiddenFps(fps) { parkedGap = gapFor(fps); repace(); },
    // what the page drew since the last ask, for the mod's log
    takeStats() {
      const answer = { frames, parkedFrames, parked, focused: document.hasFocus(), visibility: document.visibilityState };
      frames = 0;
      parkedFrames = 0;
      return answer;
    },
  };
  if (ov && ov.onRequest) ov.onRequest('stats', () => JSON.stringify(window.SatelliteOverlayKit.takeStats()));
  // {"hiddenFps": n, "syncTiles": bool}, both overlays
  on('drawing', (json) => {
    let d;
    try { d = JSON.parse(json); } catch (e) { return; }
    if (d.hiddenFps !== undefined) window.SatelliteOverlayKit.setHiddenFps(d.hiddenFps);
    if (d.syncTiles !== undefined) setSyncTiles(d.syncTiles);
  });
})();
