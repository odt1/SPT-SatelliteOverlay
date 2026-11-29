// SatelliteOverlay: what both adapters share, injected by the mod's proxy ahead of Satellite's own scripts.
// Satellite draws in one requestAnimationFrame loop; wrapping requestAnimationFrame before its script loads lets the
// mod set how often that loop runs: a few times a second while the overlay is out of sight (parked), so it opens on
// a current picture, and at most the minimap's frame rate cap while it is shown.
(() => {
  'use strict';
  const PARKED_GAP_MS = 250;
  let parked = false;
  let liveGap = 0;
  let openFrame = -1e9;
  let frames = 0, parkedFrames = 0;
  const raf = window.requestAnimationFrame.bind(window);
  const caf = window.cancelAnimationFrame.bind(window);
  const pending = new Map();
  let nextId = 1;
  window.requestAnimationFrame = (callback) => {
    const id = nextId++;
    const tick = (t) => {
      if (!pending.has(id)) return;
      if (t !== openFrame) {
        const gap = parked ? PARKED_GAP_MS : liveGap;
        // (a tenth below the gap: frames arrive with jitter, and a frame a hair early would halve the rate)
        if (gap > 0 && t - openFrame < gap * 0.9) { pending.set(id, raf(tick)); return; }
        // every callback of an open frame runs; the frames between are skipped
        openFrame = t;
        if (parked) parkedFrames++; else frames++;
      }
      pending.delete(id);
      callback(t);
    };
    pending.set(id, raf(tick));
    return id;
  };
  window.cancelAnimationFrame = (id) => {
    const handle = pending.get(id);
    if (handle !== undefined) { caf(handle); pending.delete(id); }
  };

  // the mod's own object; window.overlay is the library's
  window.SatelliteOverlayKit = {
    setParked(on) { parked = !!on; },
    get parked() { return parked; },
    // at most this many frames a second while shown; 0 for every frame
    setFrameCap(fps) { liveGap = fps > 0 ? 1000 / fps : 0; },
    // what the page drew since the last ask, for the mod's log
    takeStats() {
      const answer = { frames, parkedFrames, parked, focused: document.hasFocus(), visibility: document.visibilityState };
      frames = 0;
      parkedFrames = 0;
      return answer;
    },
  };
  // WebOverlay's window.overlay belongs to the overlay's own document. The flyout shows Satellite in an iframe of the
  // mod's flyout.html (the same origin), so there it is the top document's.
  let ov = window.overlay;
  try { if (window.top !== window && window.top.overlay) ov = window.top.overlay; } catch (e) { /* not ours: keep our own */ }
  window.SatelliteOverlayKit.overlay = ov;
  if (ov && ov.onRequest) ov.onRequest('stats', () => JSON.stringify(window.SatelliteOverlayKit.takeStats()));
})();
