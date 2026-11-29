// SatelliteOverlay: the flyout's adapter, injected by the mod's proxy ahead of Satellite's own scripts, after
// adapter-common.js. The flyout is a glass HUD (the mod's flyout.html) with this page in an iframe. It takes the
// mouse and never the keyboard: the game keeps the keyboard, and while the flyout is in use the mod sends the keys
// pressed here. They become key events Satellite handles as its own, and what they type goes into the text field the
// mouse put the focus in. The mod closes the flyout on its key unless this page says a text field has the focus, and
// on Tab; Esc is Satellite's while it has something to close, and then closes the flyout.
(() => {
  'use strict';
  const cfg = window.SatelliteOverlay || {};
  const kit = window.SatelliteOverlayKit;
  const ov = (kit && kit.overlay) || window.overlay;
  let key = cfg.key || { code: 'KeyM', ctrl: false, shift: false, alt: false };
  const send = (what) => { if (ov && ov.send) ov.send('flyout', what); };

  // Satellite's fullscreen fills the flyout's whole window, which is cut down to the box, so its interface ends up
  // off the visible part. With no fullscreen in the browser Satellite hides its button, and F does nothing.
  try { delete Element.prototype.requestFullscreen; } catch (e) { /* the button stays */ }

  // Between uses the flyout stays up with nothing of it on screen; Satellite keeps drawing there a few times a second
  // (adapter-common.js), so a peek opens on where the player is now.
  if (kit) kit.setParked(true);

  const typing = (t) => t && (t instanceof HTMLInputElement || t instanceof HTMLTextAreaElement || t instanceof HTMLSelectElement || t.isContentEditable);
  const hidden = (id) => { const el = document.getElementById(id); return !el || el.hidden; };

  function state(s) {
    const parked = s !== 'live';
    if (kit) kit.setParked(parked);
    // put away: the next use starts with nothing typed into, so the flyout key closes it again
    if (parked && typing(document.activeElement)) document.activeElement.blur();
  }

  // The mod is told whether a text field has the focus, so the flyout key types there instead of closing.
  let typingNow = false;
  const updateTyping = () => {
    const now = !!typing(document.activeElement);
    if (now === typingNow) return;
    typingNow = now;
    send(now ? 'typing' : 'not typing');
  };
  document.addEventListener('focusin', updateTyping, true);
  // counted by the mod for its log: whether clicks reach the page at all
  window.addEventListener('pointerdown', () => { if (!kit || !kit.parked) send('press'); }, true);
  // during focusout the field is still the active element
  document.addEventListener('focusout', () => setTimeout(updateTyping, 0), true);

  window.addEventListener('keydown', (e) => {
    if (typing(e.target)) return;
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

  // ---- the keys the mod sends -------------------------------------------------------------------------------------
  // Once a frame while the flyout is in use: the keys that went down ('d') and up ('u') by KeyboardEvent.code, the
  // modifiers held, and the text typed in the player's own keyboard layout. e.key is made from the code as a US
  // keyboard has it, which is what Satellite's shortcuts are matched on.
  const SHIFTED_DIGITS = ')!@#$%^&*(';
  const SIGNS = {
    Backquote: ['`', '~'], Minus: ['-', '_'], Equal: ['=', '+'], BracketLeft: ['[', '{'], BracketRight: [']', '}'],
    Backslash: ['\\', '|'], Semicolon: [';', ':'], Quote: ["'", '"'], Comma: [',', '<'], Period: ['.', '>'],
    Slash: ['/', '?'], Space: [' ', ' '], NumpadDecimal: ['.', '.'], NumpadDivide: ['/', '/'],
    NumpadMultiply: ['*', '*'], NumpadSubtract: ['-', '-'], NumpadAdd: ['+', '+'],
  };
  function keyOf(code, shift) {
    let m;
    if ((m = /^Key([A-Z])$/.exec(code))) return shift ? m[1] : m[1].toLowerCase();
    if ((m = /^Digit(\d)$/.exec(code))) return shift ? SHIFTED_DIGITS[+m[1]] : m[1];
    if ((m = /^Numpad(\d)$/.exec(code))) return m[1];
    if (SIGNS[code]) return SIGNS[code][shift ? 1 : 0];
    // Enter, Escape, Tab, Backspace, Delete, Insert, Home, End, PageUp, PageDown, the arrows, F1-F15: the same name
    return code;
  }

  // The text fields typed into here; the others (number, email) have no caret to work with.
  const editable = (el) => el instanceof HTMLTextAreaElement
    || (el instanceof HTMLInputElement && /^(text|search|url|tel|password)$/i.test(el.type || 'text'));
  const changed = (el) => el.dispatchEvent(new Event('input', { bubbles: true }));
  function cut(el, from, to) {
    if (from === to) return false;
    el.setRangeText('', from, to, 'end');
    return true;
  }
  function edit(el, name) {
    const start = el.selectionStart, end = el.selectionEnd, length = el.value.length;
    switch (name) {
      case 'Delete': if (cut(el, start, end > start ? end : Math.min(length, end + 1))) changed(el); break;
      case 'ArrowLeft': { const at = start === end ? Math.max(0, start - 1) : start; el.setSelectionRange(at, at); break; }
      case 'ArrowRight': { const at = start === end ? Math.min(length, end + 1) : end; el.setSelectionRange(at, at); break; }
      case 'Home': el.setSelectionRange(0, 0); break;
      case 'End': el.setSelectionRange(length, length); break;
    }
  }
  function type(el, text) {
    let any = false;
    for (const ch of text) {
      if (ch === '\b') {
        const start = el.selectionStart, end = el.selectionEnd;
        any = cut(el, end > start ? start : Math.max(0, start - 1), end) || any;
      } else if (ch >= ' ' && ch !== '\x7f') {
        el.setRangeText(ch, el.selectionStart, el.selectionEnd, 'end');
        any = true;
      }
    }
    if (any) changed(el);
  }

  function relay(batch) {
    // A key Satellite acted on types nothing: '/' puts the focus in its search box, and the '/' isn't typed there.
    let handled = false;
    for (const [kind, code] of batch.k || []) {
      const active = document.activeElement;
      const target = active && active !== document.documentElement ? active : document.body;
      const ev = new KeyboardEvent(kind === 'd' ? 'keydown' : 'keyup', {
        key: keyOf(code, !!batch.s), code, shiftKey: !!batch.s, ctrlKey: !!batch.c, altKey: !!batch.a,
        bubbles: true, cancelable: true,
      });
      target.dispatchEvent(ev);
      if (kind !== 'd') continue;
      if (ev.defaultPrevented) handled = true;
      else if (editable(target)) edit(target, ev.key);
    }
    const el = document.activeElement;
    if (batch.t && !handled && !batch.c && !batch.a && editable(el)) type(el, batch.t);
  }

  if (ov && ov.on) {
    ov.on('config', (json) => { try { const c = JSON.parse(json); if (c.key) key = c.key; } catch (e) { /* keep the old key */ } });
    ov.on('state', state);
    ov.on('keys', (json) => { let batch; try { batch = JSON.parse(json); } catch (e) { return; } relay(batch); });
  }

  // The mod sends the state and the key again on hello: this page loads after flyout.html, where they first arrived.
  const hello = () => {
    const missing = ['stage', 'panel', 'findClear'].filter((id) => !document.getElementById(id));
    send(missing.length ? 'hello missing=' + missing.join(',') : 'hello');
  };
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', hello, { once: true });
  else hello();
})();
