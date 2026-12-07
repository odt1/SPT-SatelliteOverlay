// SatelliteOverlay: the minimap's adapter, injected by the mod's proxy ahead of Satellite's own scripts, after
// adapter-common.js. The minimap is Satellite's own page in a full-screen, click-through glass HUD: everything but
// the map (#stage) is hidden, and #stage is made the minimap's box in its corner. The page keeps the full screen as
// its window, so Satellite never switches to its phone layout.
(() => {
  'use strict';
  const cfg = window.SatelliteOverlay || {};
  const kit = window.SatelliteOverlayKit;
  const ov = window.overlay;
  const send = (what) => { if (ov && ov.send) ov.send('minimap', what); };

  // ---- settings: the flyout's, read only, with the minimap's own on top -------------------------------------------
  // Both overlays load Satellite from the same address, so they share its saved settings ("livemap"). The minimap
  // shows what the flyout is set to show (markers, names, loot filters...), but follows the player with auto zoom at
  // its own spans and never opens a menu; and it never writes anything back. The mod's prefs also pick whose game it
  // shows ("player"): this game's own, so in a Fika raid it never follows a friend.
  const KEY = 'livemap';
  const store = window.localStorage;
  const proto = Storage.prototype;
  const getItem = proto.getItem, setItem = proto.setItem, removeItem = proto.removeItem, clear = proto.clear;
  let forced = Object.assign({}, cfg.prefs || {});
  const parse = (text) => { try { return JSON.parse(text || '{}') || {}; } catch (e) { return {}; } };
  proto.getItem = function (k) {
    const value = getItem.call(this, k);
    if (this !== store || k !== KEY) return value;
    return JSON.stringify(Object.assign(parse(value), forced));
  };
  proto.setItem = function (k, v) { if (this !== store) return setItem.call(this, k, v); };
  proto.removeItem = function (k) { if (this !== store) return removeItem.call(this, k); };
  proto.clear = function () { if (this !== store) return clear.call(this); };

  // A setting changed in the flyout reaches the minimap by a reload. What Satellite saves as the flyout is merely used
  // (its zoom, the map looked at, a menu opened) is left out, or every turn of the wheel there would reload it.
  const VOLATILE = new Set(['zoom', 'map', 'floor', 'follow', 'player', 'panel', 'side', 'tab', 'groups', 'feedAt', 'eventsPos',
    'rosterShut', 'feedFolded', 'hpTab', 'myPresets', 'swap']);
  const signature = (text) => {
    const p = parse(text);
    return JSON.stringify(Object.keys(p).filter((k) => !VOLATILE.has(k) && !(k in forced)).sort().map((k) => [k, p[k]]));
  };
  const loaded = signature(getItem.call(store, KEY));
  let reloading = 0;
  window.addEventListener('storage', (e) => {
    if (e.storageArea !== store || (e.key !== null && e.key !== KEY)) return;
    if (e.key !== null && signature(e.newValue) === loaded) { clearTimeout(reloading); return; }
    clearTimeout(reloading);
    reloading = setTimeout(() => location.reload(), 1000);
  });

  // ---- the box -----------------------------------------------------------------------------------------------------
  let box = Object.assign({ corner: 'TopRight', size: 275, x: 10, y: 10, circle: false, border: 2, borderColor: '', opacity: 1 }, cfg.box || {});
  const style = document.createElement('style');
  document.head.appendChild(style);
  let shapeTimer = 0;
  function layout() {
    // read dynamically so moving a windowed game across monitors with different DPI scales the box accurately
    const ratio = window.devicePixelRatio || 1;
    const px = (v) => Math.round(v / ratio) + 'px';
    const h = String(box.corner).endsWith('Left') ? 'left' : 'right';
    const v = String(box.corner).startsWith('Bottom') ? 'bottom' : 'top';
    // #RRGGBBAA from the mod; anything else is Satellite's own line colour
    const line = /^#[0-9a-f]{8}$/i.test(box.borderColor) ? box.borderColor : 'var(--line-strong)';
    style.textContent =
      'html, body { background: transparent !important; }\n' +
      'body > *:not(#stage) { display: none !important; }\n' +
      '#stage { inset: auto !important; ' + v + ': ' + px(box.y) + ' !important; ' + h + ': ' + px(box.x) + ' !important;' +
      ' width: ' + px(box.size) + ' !important; height: ' + px(box.size) + ' !important; box-sizing: border-box !important;' +
      ' border: ' + (box.border / ratio) + 'px solid ' + line + ' !important; border-radius: ' + (box.circle ? '50%' : '0') + ' !important;' +
      ' background: var(--bg) !important; opacity: ' + box.opacity + ' !important; }\n' +
      'html.ov-parked #stage { visibility: hidden !important; }\n';
    // Satellite measures its stage on resize (vw, vh): the map, its zoom and the edge marks fit the box
    window.dispatchEvent(new Event('resize'));
    // The glass window is cut down to the box: nothing outside it is composed over the game
    clearTimeout(shapeTimer);
    shapeTimer = setTimeout(() => {
      shapeTimer = 0;
      const stage = document.getElementById('stage');
      if (stage && ov && ov.setShape) ov.setShape([stage]);
    }, 50);
  }
  layout();
  // WebOverlay does not rescale SetShape when the game changes resolution or window size: re-apply when the viewport
  // or DPI changes (guarded by dimensions so layout()'s own synthetic resize event never recurses).
  let lastW = window.innerWidth, lastH = window.innerHeight, lastDpr = window.devicePixelRatio || 1;
  window.addEventListener('resize', () => {
    const w = window.innerWidth, h = window.innerHeight, dpr = window.devicePixelRatio || 1;
    if (w === lastW && h === lastH && dpr === lastDpr) return;
    lastW = w; lastH = h; lastDpr = dpr;
    layout();
  });

  // ---- zoom: Satellite's own auto zoom, at the spans the mod sends --------------------------------------------------
  function spans(s) {
    forced = Object.assign({}, forced, { spanIn: s.in, spanOut: s.out });
    // Satellite's sliders hold minus the metres (closer to the right); "input" applies them at once. Their 5 m steps
    // are dropped (nobody sees these sliders), so the zoom keys' steps arrive as they are.
    for (const [id, metres] of [['optSpanIn', s.in], ['optSpanOut', s.out]]) {
      const slider = document.getElementById(id);
      if (!slider) continue;
      slider.step = 'any';
      slider.value = String(-metres);
      slider.dispatchEvent(new Event('input'));
    }
  }

  // ---- shown or parked ---------------------------------------------------------------------------------------------
  function state(s) {
    const parked = s !== 'live';
    if (kit) kit.setParked(parked);
    document.documentElement.classList.toggle('ov-parked', parked);
  }
  state(cfg.state || 'parked');
  if (kit) kit.setFrameCap(+cfg.fps || 0);

  if (ov && ov.on) {
    ov.on('box', (json) => { try { box = Object.assign(box, JSON.parse(json)); layout(); } catch (e) { /* keep the box */ } });
    ov.on('spans', (json) => { try { spans(JSON.parse(json)); } catch (e) { /* keep the spans */ } });
    ov.on('fps', (fps) => { if (kit) kit.setFrameCap(+fps || 0); });
    ov.on('state', state);
  }

  const hello = () => {
    const missing = ['stage', 'optSpanIn', 'optSpanOut'].filter((id) => !document.getElementById(id));
    send(missing.length ? 'hello missing=' + missing.join(',') : 'hello');
    layout();
  };
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', hello, { once: true });
  else hello();
})();
