// SatelliteOverlay: the flyout's adapter, injected by the mod's proxy ahead of Satellite's own scripts.
// While the flyout has the keyboard the game hears nothing, so the flyout key and Esc are caught here first and
// handed to the mod. Everything else is Satellite's.
(() => {
  'use strict';
  const cfg = window.SatelliteOverlay || {};
  let key = cfg.key || { code: 'KeyM', ctrl: false, shift: false, alt: false };
  const ov = window.overlay;
  const send = (what) => { if (ov && ov.send) ov.send('flyout', what); };
  if (ov && ov.on) ov.on('config', (json) => { try { const c = JSON.parse(json); if (c.key) key = c.key; } catch (e) { /* keep the old key */ } });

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

  const hello = () => {
    const missing = ['stage', 'panel', 'findClear'].filter((id) => !document.getElementById(id));
    send(missing.length ? 'hello missing=' + missing.join(',') : 'hello');
  };
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', hello, { once: true });
  else hello();
})();
