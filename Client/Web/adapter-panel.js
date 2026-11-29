// SatelliteOverlay: the flyout's adapter, injected by the mod's proxy ahead of Satellite's own scripts.
// While the flyout has the keyboard the game hears nothing, so the flyout key and Esc are caught here first and
// handed to the mod. Everything else is Satellite's.
(() => {
  'use strict';
  const cfg = window.SatelliteOverlay || {};
  let key = cfg.key || { code: 'KeyM', ctrl: false, shift: false, alt: false };
  const ov = window.overlay;
  const send = (what) => { if (ov && ov.send) ov.send('flyout', what); };

  // ---- drawing while parked --------------------------------------------------------------------------------------
  // Between peeks the flyout stays up with nothing of it on screen, so a peek needs no focus change. Satellite keeps
  // drawing there, held to a few frames a second: enough that a peek opens on where the player is now, not on a
  // picture from the last peek that then slides over.
  const PARKED_GAP_MS = 250;
  let parked = false;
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
      if (parked) {
        // every callback of an open frame runs; the frames between are skipped
        if (t !== openFrame && t - openFrame < PARKED_GAP_MS) { pending.set(id, raf(tick)); return; }
        if (t !== openFrame) { openFrame = t; parkedFrames++; }
      } else if (t !== openFrame) {
        openFrame = t;
        frames++;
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

  if (ov && ov.on) {
    ov.on('config', (json) => { try { const c = JSON.parse(json); if (c.key) key = c.key; } catch (e) { /* keep the old key */ } });
    ov.on('state', (state) => { parked = state === 'parked'; });
  }
  if (ov && ov.onRequest) {
    // what the page drew since the last ask, for the mod's log
    ov.onRequest('stats', () => {
      const answer = JSON.stringify({ frames, parkedFrames, parked, focused: document.hasFocus(), visibility: document.visibilityState });
      frames = 0;
      parkedFrames = 0;
      return answer;
    });
  }

  // ---- keys ------------------------------------------------------------------------------------------------------
  const typing = (t) => t && (t instanceof HTMLInputElement || t instanceof HTMLTextAreaElement || t instanceof HTMLSelectElement || t.isContentEditable);
  const hidden = (id) => { const el = document.getElementById(id); return !el || el.hidden; };

  window.addEventListener('keydown', (e) => {
    if (typing(e.target)) return;
    // the key still held from the tap that opened the flyout repeats into the page
    if (e.repeat && e.code === key.code) { e.preventDefault(); e.stopImmediatePropagation(); return; }
    if (e.code === key.code && e.ctrlKey === !!key.ctrl && e.shiftKey === !!key.shift && e.altKey === !!key.alt) {
      e.preventDefault();
      e.stopImmediatePropagation();
      send('close');
      return;
    }
    // Esc is Satellite's while it has something to close (its menu, a search); after that it closes the flyout.
    // A building pressed open is kept in Satellite's script, out of sight, so Esc closes the flyout over one.
    if (e.key === 'Escape' && !e.ctrlKey && !e.altKey && !e.metaKey && hidden('panel') && hidden('findClear')) {
      e.preventDefault();
      e.stopImmediatePropagation();
      send('close');
    }
  }, true);

  // Until the page is clicked, the flyout's window holds the keyboard rather than the page, and the mod hears the
  // keys itself; it has to know which of the two it is.
  window.addEventListener('focus', () => send('focus'));
  window.addEventListener('blur', () => send('blur'));

  const hello = () => {
    const missing = ['stage', 'panel', 'findClear'].filter((id) => !document.getElementById(id));
    send(missing.length ? 'hello missing=' + missing.join(',') : 'hello');
  };
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', hello, { once: true });
  else hello();
})();
