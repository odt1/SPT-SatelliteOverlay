// SatelliteOverlay: the flyout's adapter, injected by the mod's proxy ahead of Satellite's own scripts, after
// adapter-common.js. The flyout is a glass HUD (the mod's flyout.html) with this page in an iframe. It takes the
// mouse and never the keyboard: the game keeps the keyboard, and while the flyout is in use the mod sends the keys
// pressed here. They become key events Satellite handles as its own, and what they type goes into the text field the
// mouse put the focus in. The mod closes the flyout on its key unless this page says a text field has the focus, and
// on Tab; Esc is Satellite's while it has something to close, and then closes the flyout. Satellite's questions
// (prompt, confirm, alert) are asked in the page, and its settings file is saved and opened through the mod. The
// mod's floor keys step through the floors of the building shown.
(() => {
  'use strict';
  const cfg = window.SatelliteOverlay || {};
  const kit = window.SatelliteOverlayKit;
  const ov = (kit && kit.overlay) || window.overlay;
  // the handlers on the flyout page's overlay, let go of when Satellite reloads itself (adapter-common.js)
  const on = (channel, fn) => { if (kit) kit.on(channel, fn); else if (ov && ov.on) ov.on(channel, fn); };
  let key = cfg.key || { code: 'KeyM', ctrl: false, shift: false, alt: false };
  const send = (what) => { if (ov && ov.send) ov.send('flyout', what); };

  // Between uses the flyout stays up with nothing of it on screen; Satellite keeps drawing there as often as the mod's
  // "Redraws while hidden" says (adapter-common.js), so a peek opens on where the player is now.
  if (kit) kit.setParked(true);

  // The text fields typed into here; the others (number, email) have no caret to work with. Checkboxes, sliders, lists
  // and buttons take the focus when clicked, but nothing is typed into them: the flyout key still closes the flyout.
  const editable = (el) => el instanceof HTMLTextAreaElement
    || (el instanceof HTMLInputElement && /^(text|search|url|tel|password)$/i.test(el.type || 'text'));
  const hidden = (id) => { const el = document.getElementById(id); return !el || el.hidden; };

  // ---- the floor keys -------------------------------------------------------------------------------------------------
  // While the flyout is up, the mod's floor keys (the mouse's side buttons by default) step through the floors of the
  // building Satellite shows, as the arrows of its floor badge do: the mod sends 'up' or 'down'. Down from the lowest
  // floor is the whole map from above (Satellite's Floor setting "From above", while the flyout is up), and up from
  // there the building again, on its lowest floor. A floor picked with them goes back to the player's own when the
  // flyout is put away, so the next peek opens on the floor the player is on; a floor picked with Satellite's own
  // badge or its [ ] keys is kept, as Satellite keeps it.
  let floorButtons = Array.isArray(cfg.floorButtons) ? cfg.floorButtons : [];
  let keyFloor = false; // the floor shown was last picked with the floor keys
  // The Floor setting the floor keys put on "From above" ('auto' or a floor's number), or null. Satellite saves the
  // setting, so it's kept in the page's storage too: should the page go before it's put back (the game shut with the
  // flyout up), it's put back here, before Satellite reads its settings.
  const ABOVE = 'satelliteOverlay.floorAbove';
  let above = null, lowestWait = 0;
  try {
    const was = localStorage.getItem(ABOVE);
    if (was !== null) {
      const prefs = JSON.parse(localStorage.getItem('livemap') || '{}') || {};
      if (prefs.floor === 0) { prefs.floor = was === 'auto' ? was : +was; localStorage.setItem('livemap', JSON.stringify(prefs)); }
      localStorage.removeItem(ABOVE);
    }
  } catch (e) { /* no storage */ }
  const forgetAbove = () => { above = null; try { localStorage.removeItem(ABOVE); } catch (e) { /* no storage */ } };
  // Satellite's own Floor list in its settings, set as the player would: its handler saves it and draws the map again
  function floorSetting(value) {
    const pick = document.getElementById('optFloor');
    if (!pick) return false;
    const was = pick.value;
    pick.value = value;
    // (a map without floors has no list to pick from)
    if (pick.value !== value) { pick.value = was; return false; }
    pick.dispatchEvent(new Event('change'));
    return true;
  }
  // A building clicked open (Satellite's `opened`) overrides optFloor='0', so setting Floor to "From above" alone
  // leaves it open. Toggling optPressOpen off and back on clears `opened` synchronously; suppressing setItem('livemap')
  // during the bounce keeps it out of localStorage so the minimap never sees a settings change and reloads.
  function closeOpened() {
    const box = document.getElementById('optPressOpen');
    if (!box || !box.checked) return false;
    const proto = Storage.prototype, setItem = proto.setItem;
    proto.setItem = function (k, v) { if (this !== window.localStorage || k !== 'livemap') return setItem.call(this, k, v); };
    try {
      box.checked = false;
      box.dispatchEvent(new Event('change'));
      box.checked = true;
      box.dispatchEvent(new Event('change'));
    } finally {
      proto.setItem = setItem;
    }
    return true;
  }
  function leaveAbove() {
    if (above === null) return;
    // (not put back: it's left to the next page load)
    if (!floorSetting(above)) { above = null; return; }
    forgetAbove();
  }
  // up from above: the lowest floor, once Satellite shows the building (it waits a moment before it shows a floor)
  function lowestFloor(tries) {
    const badge = document.getElementById('floorBadge'), down = document.getElementById('floorDown');
    if (!badge || !down) return;
    if (badge.hidden) { if (tries > 0) lowestWait = setTimeout(() => lowestFloor(tries - 1), 50); return; }
    for (let i = 0; i < 50 && !down.disabled; i++) down.click();
  }
  function floorKey(direction) {
    const badge = document.getElementById('floorBadge');
    const arrow = document.getElementById(direction === 'up' ? 'floorUp' : 'floorDown');
    if (!badge || !arrow) return;
    clearTimeout(lowestWait);
    if (!badge.hidden) {
      const pick = document.getElementById('optFloor');
      if (direction === 'down' && arrow.disabled) {
        closeOpened();
        if (above === null && pick && pick.value !== '0') {
          const was = pick.value;
          if (!floorSetting('0')) return;
          above = was;
          try { localStorage.setItem(ABOVE, was); } catch (e) { /* no storage */ }
        }
      } else {
        // (no floor that way: the arrow is disabled and takes no click)
        arrow.click();
      }
      keyFloor = true;
    } else if (direction === 'up' && above !== null) {
      leaveAbove();
      lowestFloor(20);
      keyFloor = true;
    }
  }
  function dropKeyFloor() {
    clearTimeout(lowestWait);
    leaveAbove();
    if (!keyFloor) return;
    keyFloor = false;
    // the badge's floor name, pressed: Satellite goes back to the floor it would show by itself
    const name = document.getElementById('floorText');
    if (name) name.click();
  }
  document.addEventListener('click', (e) => {
    if (e.isTrusted && e.target instanceof Element && e.target.closest('#floorBadge')) keyFloor = false;
  }, true);
  // the Floor setting changed by the player meanwhile is theirs
  document.addEventListener('change', (e) => {
    if (e.isTrusted && e.target instanceof Element && e.target.id === 'optFloor' && above !== null) forgetAbove();
  }, true);
  // A mouse button that is a floor key is the mod's: Satellite would take it for a press on the map (it doesn't ask
  // which button was pressed), and the browser for back or forward. (In headless Edge the back button takes a page or
  // an iframe back unless its pointerup or mouseup is cancelled.)
  for (const type of ['pointerdown', 'pointerup', 'mousedown', 'mouseup', 'auxclick']) {
    window.addEventListener(type, (e) => {
      if (!floorButtons.includes(e.button)) return;
      e.preventDefault();
      e.stopImmediatePropagation();
    }, true);
  }

  function state(s) {
    const parked = s !== 'live';
    if (kit) kit.setParked(parked);
    // put away: a question still up is declined, and the next use starts with nothing typed into, so the flyout key
    // closes it again
    if (parked) endDialog(undefined);
    if (parked && editable(document.activeElement)) document.activeElement.blur();
    if (parked) dropKeyFloor();
  }

  // The mod is told whether a text field has the focus, so the flyout key types there instead of closing.
  let typingNow = false;
  const updateTyping = () => {
    const now = !!editable(document.activeElement);
    if (now === typingNow) return;
    typingNow = now;
    send(now ? 'typing' : 'not typing');
  };
  document.addEventListener('focusin', updateTyping, true);
  // counted by the mod for its log: whether clicks reach the page at all
  window.addEventListener('pointerdown', () => { if (!kit || !kit.parked) send('press'); }, true);
  // during focusout the field is still the active element
  document.addEventListener('focusout', () => setTimeout(updateTyping, 0), true);

  // ---- Satellite's questions, asked in the page ---------------------------------------------------------------------
  // WebOverlay turns the browser's own dialogs off (one would freeze the overlay), so prompt() and confirm() answer
  // "cancel" at once: saving a preset, deleting one and resetting every setting did nothing (0.4.7, in game). The
  // adapter asks in the page instead. A browser dialog holds the script until it is answered, and one in the page
  // can't: the first time through, the question is answered "cancel" and shown, and once the player answers it, the
  // click that asked is made again with the answer ready for it. Satellite asks before it changes anything, so the
  // first time through changed nothing.
  let dialog = null; // the question on screen: { root, input, accept, done }
  let replay = null; // while a click is made again: { answers, at }, the answers in the order they were asked
  const css = document.createElement('style');
  css.textContent = [
    '#ovDialog { position: fixed; inset: 0; z-index: 2147483000; display: flex; align-items: center; justify-content: center; background: rgba(0, 0, 0, 0.45); cursor: var(--cur); }',
    '#ovDialog > div { display: flex; flex-direction: column; gap: 12px; box-sizing: border-box; min-width: 340px; max-width: min(620px, 90vw); max-height: 80vh; padding: 16px 18px; border: 1px solid var(--line-strong); border-radius: var(--radius); background: var(--panel-solid); color: var(--text); font-family: var(--font); box-shadow: var(--shadow); }',
    '#ovDialog p { margin: 0; white-space: pre-wrap; line-height: 1.4; }',
    '#ovDialog small { color: var(--dim); overflow-wrap: anywhere; }',
    '#ovDialog input { box-sizing: border-box; width: 100%; padding: 7px 9px; border: 1px solid var(--line-strong); border-radius: var(--radius-small); outline: 0; background: var(--bg); color: var(--text); font: inherit; cursor: var(--cur-text); }',
    '#ovDialog button { padding: 6px 16px; border: 1px solid var(--line); border-radius: var(--radius-small); background: var(--hover); color: var(--text); font: inherit; }',
    '#ovDialog .ovFiles { display: flex; flex-direction: column; gap: 4px; overflow-y: auto; }',
    '#ovDialog .ovFiles button { display: flex; justify-content: space-between; gap: 16px; text-align: left; }',
    '#ovDialog .ovFiles small { flex: none; }',
    '#ovDialog .ovButtons { display: flex; justify-content: flex-end; gap: 8px; }',
    '#ovDialog .ovOk { border-color: var(--line-strong); background: var(--accent-soft); color: var(--accent); }',
  ].join('\n');
  document.head.appendChild(css);

  // text: the question; note: a smaller line under it; field: what a text field starts with (a prompt); items:
  // [{ label, sub, value }] to pick one of; cancel: whether it can be declined. done(answer) gets true for OK, the
  // text typed, or the item picked; undefined when declined (Cancel, Esc, the flyout put away).
  function ask({ text, note, field, items, cancel }, done) {
    endDialog(undefined);
    const make = (tag, parent, cls, content) => {
      const el = document.createElement(tag);
      if (cls) el.className = cls;
      if (content !== undefined) el.textContent = content;
      parent.appendChild(el);
      return el;
    };
    const button = (parent, cls, label, fn) => { const b = make('button', parent, cls, label); b.type = 'button'; b.onclick = fn; return b; };
    const root = document.createElement('div');
    root.id = 'ovDialog';
    // Satellite's own handlers on the way up (a click outside its map picker closes it) don't hear the dialog's clicks
    for (const type of ['pointerdown', 'pointerup', 'mousedown', 'mouseup', 'click', 'dblclick', 'wheel', 'contextmenu']) {
      root.addEventListener(type, (e) => e.stopPropagation());
    }
    const box = make('div', root);
    box.setAttribute('role', 'dialog');
    make('p', box, '', text);
    if (note) make('small', box, '', note);
    const input = field === undefined ? null : make('input', box);
    if (input) { input.type = 'text'; input.value = field; input.spellcheck = false; }
    if (items) {
      const list = make('div', box, 'ovFiles');
      for (const item of items) {
        const b = button(list, '', undefined, () => endDialog(item.value));
        make('span', b, '', item.label);
        if (item.sub) make('small', b, '', item.sub);
      }
    }
    const row = make('div', box, 'ovButtons');
    const accept = items ? null : () => endDialog(input ? input.value : true);
    if (cancel || items) button(row, '', 'Cancel', () => endDialog(undefined));
    if (accept) button(row, 'ovOk', 'OK', accept);
    dialog = { root, input, accept, done };
    // nothing goes on being typed into a field of Satellite's behind it
    const active = document.activeElement;
    if (active && active !== document.body && active.blur) active.blur();
    document.body.appendChild(root);
    if (input) { input.focus(); input.select(); }
    updateTyping();
  }
  function endDialog(answer) {
    if (!dialog) return;
    const { root, done } = dialog;
    dialog = null;
    // (a focused element taken out of the page tells no one that it lost the focus)
    if (root.contains(document.activeElement)) document.activeElement.blur();
    root.remove();
    updateTyping();
    if (done) done(answer);
  }
  // While a question is up the keys are its own: Enter is OK, Esc declines, typing goes into its field, and nothing
  // reaches Satellite's shortcuts behind it.
  function dialogKey(e) {
    const own = dialog;
    if (e.key === 'Escape') endDialog(undefined);
    else if (e.key === 'Enter' && own.accept) own.accept();
    else if (e.target === own.input) { e.stopImmediatePropagation(); return; }
    e.preventDefault();
    e.stopImmediatePropagation();
  }
  window.addEventListener('keyup', (e) => { if (dialog) e.stopImmediatePropagation(); }, true);

  const again = (ev) => {
    if (ev.type === 'click' && typeof ev.target.click === 'function') ev.target.click();
    else ev.target.dispatchEvent(new ev.constructor(ev.type, ev));
  };
  function asker(kind) {
    const declined = kind === 'prompt' ? null : kind === 'confirm' ? false : undefined;
    return function (message, value) {
      const text = message === undefined ? '' : String(message);
      // (made again, Satellite says again what it said before the question answered: shown once is enough)
      if (kind === 'alert') { if (!replay || replay.at >= replay.answers.length) ask({ text }); return undefined; }
      if (replay && replay.at < replay.answers.length) return replay.answers[replay.at++];
      // the event being handled is the click (or key) that asked; without one there is nothing to make again
      const ev = window.event;
      if (!ev || !ev.target || typeof ev.target.dispatchEvent !== 'function') return declined;
      const before = replay ? replay.answers.slice(0, replay.at) : [];
      const field = kind === 'prompt' ? (value === undefined ? '' : String(value)) : undefined;
      ask({ text, field, cancel: true }, (answer) => {
        if (answer === undefined || !ev.target.isConnected) return;
        replay = { answers: before.concat([answer]), at: 0 };
        try { again(ev); } finally { replay = null; }
      });
      return declined;
    };
  }
  window.alert = asker('alert');
  window.confirm = asker('confirm');
  window.prompt = asker('prompt');

  // ---- files: Export and Import of Satellite's settings -------------------------------------------------------------
  // In a browser, Export downloads satellite-settings.json and Import opens the browser's file picker. In the flyout
  // WebOverlay blocks the download, and a file picker would be a window over the game that takes the keyboard from it.
  // So the mod keeps the files, in its own folder (PageFiles.cs), and the picker is a list in the page.
  // Only .json files: Satellite's settings.
  const parsed = (text) => { try { return JSON.parse(text); } catch (e) { return null; } };
  const request = (channel, payload) =>
    (ov && ov.request ? Promise.resolve(ov.request(channel, payload, 20000)).catch(() => null) : Promise.resolve(null)).then(parsed);
  const why = (answer) => (answer && answer.error) || 'the game did not answer';

  const anchorClick = HTMLAnchorElement.prototype.click;
  HTMLAnchorElement.prototype.click = function () {
    const name = this.getAttribute('download');
    if (name && /\.json$/i.test(name) && /^(blob|data):/i.test(this.href)) { saveFile(this.href, name); return; }
    anchorClick.call(this);
  };
  async function saveFile(href, name) {
    let text = null;
    try { text = await (await fetch(href)).text(); } catch (e) { /* said below */ }
    const answer = text === null ? null : await request('save-file', name + '\n' + text);
    if (answer && answer.path) ask({ text: "Saved to the mod's folder.", note: answer.path });
    else ask({ text: 'Not saved: ' + why(answer) + '.' });
  }

  const inputClick = HTMLInputElement.prototype.click;
  HTMLInputElement.prototype.click = function () {
    if (this.type === 'file' && /(^|,)\s*(\.json|application\/json)\s*(?=,|$)/i.test(this.accept)) { pickFile(this); return; }
    inputClick.call(this);
  };
  async function pickFile(input) {
    const list = await request('list-files', '');
    if (!list || !Array.isArray(list.files)) { ask({ text: 'No files to open: ' + why(list) + '.' }); return; }
    if (!list.files.length) { ask({ text: "There are no .json files in the mod's folder. Export saves them there; settings saved from Satellite in a browser open here once copied in.", note: list.folder }); return; }
    const items = list.files.map((f) => ({ label: f.name, sub: new Date(f.time).toLocaleString(), value: f }));
    ask({ text: "Open a file from the mod's folder:", note: list.folder, items }, async (f) => {
      if (!f) return;
      const got = await request('open-file', f.name);
      if (!got || typeof got.text !== 'string') { ask({ text: 'Could not open ' + f.name + ': ' + why(got) + '.' }); return; }
      // as the browser's picker leaves it: the file in the input, and its change event, which Satellite reads it on
      const picked = new DataTransfer();
      picked.items.add(new File([got.text], f.name, { type: 'application/json', lastModified: f.time }));
      input.files = picked.files;
      input.dispatchEvent(new Event('input', { bubbles: true }));
      input.dispatchEvent(new Event('change', { bubbles: true }));
    });
  }

  window.addEventListener('keydown', (e) => {
    if (dialog) { dialogKey(e); return; }
    if (editable(e.target)) return;
    // Satellite's own floor keys: a floor picked with them is the player's to keep
    if (!e.ctrlKey && !e.altKey && !e.metaKey && ['[', ']', 'PageUp', 'PageDown'].includes(e.key)) keyFloor = false;
    if (e.code === key.code && e.ctrlKey === !!key.ctrl && e.shiftKey === !!key.shift && e.altKey === !!key.alt) {
      e.preventDefault();
      e.stopImmediatePropagation();
      send('close');
      return;
    }
    // Esc is Satellite's while it has something to close (a loot or container card, a Raid history replay map, its
    // menu, a search, the map picker); after that it closes the flyout. A building pressed open is kept in Satellite's
    // script, out of sight, so Esc closes the flyout over one.
    if (e.key === 'Escape' && !e.ctrlKey && !e.altKey && !e.metaKey
      && hidden('panel') && hidden('findClear') && hidden('mapMenu')
      && !document.querySelector('.spawnCard')
      && !(document.body && document.body.classList.contains('hpMap'))) {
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
    if (code === 'NumpadEnter') return 'Enter';
    // Enter, Escape, Tab, Backspace, Delete, Insert, Home, End, PageUp, PageDown, the arrows, F1-F15: the same name
    return code;
  }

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
      // A key goes to the text field it's typed into, else to the page: Satellite's shortcuts ignore keys aimed at a
      // checkbox or a slider, and a key sent there would do nothing at all.
      const active = document.activeElement;
      const target = editable(active) ? active : document.body;
      const ev = new KeyboardEvent(kind === 'd' ? 'keydown' : 'keyup', {
        key: keyOf(code, !!batch.s), code, shiftKey: !!batch.s, ctrlKey: !!batch.c, altKey: !!batch.a,
        bubbles: true, cancelable: true,
      });
      target.dispatchEvent(ev);
      if (kind !== 'd') continue;
      if (ev.defaultPrevented) handled = true;
      else if (editable(target)) edit(target, ev.key);
    }
    // Ctrl or Alt held types nothing, but both together are AltGr, which types the characters of many keyboards
    // (ł, ś, @, €); what was typed arrives as text either way, and a Ctrl+key alone brings no text.
    const el = document.activeElement;
    if (batch.t && !handled && !!batch.c === !!batch.a && editable(el)) type(el, batch.t);
  }

  on('config', (json) => {
    try {
      const c = JSON.parse(json);
      if (c.key) key = c.key;
      if (Array.isArray(c.floorButtons)) floorButtons = c.floorButtons;
    } catch (e) { /* keep the old keys */ }
  });
  on('state', state);
  on('keys', (json) => { let batch; try { batch = JSON.parse(json); } catch (e) { return; } relay(batch); });
  on('floor', floorKey);

  // The mod sends the state and the key again on hello: this page loads after flyout.html, where they first arrived.
  const hello = () => {
    const missing = ['stage', 'panel', 'findClear', 'mapMenu', 'floorBadge', 'floorUp', 'floorDown', 'floorText', 'optFloor', 'optPressOpen'].filter((id) => !document.getElementById(id));
    send(missing.length ? 'hello missing=' + missing.join(',') : 'hello');
  };
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', hello, { once: true });
  else hello();
})();
