// SatelliteOverlay's browser checks: Satellite's page with the mod's adapters, through the mod's own proxy, in headless
// Edge, with window.overlay stubbed as WebOverlay has it (in the overlay's own document only, as in the game: the
// flyout's Satellite page must find it in the top document). run.ps1 starts the test host and runs this.
//
//   node checks.js <proxy origin> <origin of the proxy with no server> <origin of the file requests>
//                  <the files' folder> <msedge.exe> [part of a check's name...]
//
// Each check runs in a browser context of its own (its own localStorage). The test host's page configs are in
// host/Program.cs; the values below (box, spans, key) are those.
'use strict';
const fs = require('fs');
const http = require('http');
const path = require('path');
const puppeteer = require('puppeteer-core');

// filesOrigin answers the flyout's file requests with the mod's PageFiles over the folder modFolder (the mod's own
// folder in the game)
const [origin, deadOrigin, filesOrigin, modFolder, edge, ...filters] = process.argv.slice(2);
// the game's own SPT session, as host/Program.cs puts it in the minimap's config
const OWN_SESSION = '0123456789abcdef01234567';
const wait = (ms) => new Promise((resolve) => setTimeout(resolve, ms));
const checks = [];
const check = (name, fn) => checks.push({ name, fn });

class Failed extends Error {}
const expect = (ok, what) => { if (!ok) throw new Failed(what); };
const json = (value) => JSON.stringify(value);

// ---- the stand-in for WebOverlay's window.overlay ------------------------------------------------------------------

function stub(filesOrigin) {
  // every document: the streams it opens (Satellite's api/stream, with ?session= for the game it follows)
  window.__streams = [];
  const Source = window.EventSource;
  window.EventSource = function (url, options) { window.__streams.push(String(url)); return new Source(url, options); };
  Object.assign(window.EventSource, { CONNECTING: 0, OPEN: 1, CLOSED: 2 });
  window.EventSource.prototype = Source.prototype;
  if (window.top !== window) return;
  const handlers = {};
  const test = { sent: [], shapes: [], handlers, requests: {}, asked: [] };
  window.__test = test;
  window.overlay = {
    send(channel, payload) { test.sent.push(channel + ':' + payload); },
    on(channel, fn) { (handlers[channel] = handlers[channel] || []).push(fn); },
    off(channel, fn) { const list = handlers[channel] || []; const at = list.indexOf(fn); if (at >= 0) list.splice(at, 1); },
    onRequest(channel, fn) { test.requests[channel] = fn; },
    // the page asking C#: the test host answers the file requests as Flyout.Create has PageFiles answer them
    request(channel, payload) {
      test.asked.push(channel);
      return fetch(filesOrigin + '/files/' + channel, { method: 'POST', body: payload })
        .then((r) => (r.ok ? r.text() : null), () => null);
    },
    setShape(elements) { test.shapes.push(elements.map((el) => el.id || el.tagName)); },
  };
  // what C#'s IWebOverlay.Post does: the payload to every handler of the channel
  test.post = (channel, payload) => (handlers[channel] || []).slice().forEach((fn) => fn(payload));
  test.count = (channel) => (handlers[channel] || []).length;
}

async function newPage(context) {
  const page = await context.newPage();
  page.errors = [];
  page.on('pageerror', (e) => page.errors.push(e.message));
  await page.setViewport({ width: 2560, height: 1440, deviceScaleFactor: 1 });
  await page.evaluateOnNewDocument(stub, filesOrigin);
  return page;
}

const sent = (page) => page.evaluate(() => window.__test.sent.slice());
const clearSent = (page) => page.evaluate(() => { window.__test.sent.length = 0; });
const post = (page, channel, payload) =>
  page.evaluate((c, p) => window.__test.post(c, p), channel, typeof payload === 'string' ? payload : json(payload));
const noPageErrors = (page) => expect(page.errors.length === 0, 'the page threw: ' + page.errors.join(' | '));

async function openMini(context) {
  const page = await newPage(context);
  page.loads = 0;
  page.on('load', () => page.loads++);
  await page.goto(origin + '/satellite/?ov=mini', { waitUntil: 'load', timeout: 30000 });
  await page.waitForFunction(() => window.__test.sent.some((m) => m.startsWith('minimap:hello')), { timeout: 15000 });
  await wait(1000);
  return page;
}

async function openFlyout(context) {
  const page = await newPage(context);
  await page.goto(origin + '/ov/flyout.html', { waitUntil: 'load', timeout: 30000 });
  await page.waitForFunction(() => window.__test.sent.some((m) => m.startsWith('flyout:hello')), { timeout: 15000 });
  await wait(1000);
  page.sat = page.frames().find((f) => f.url().includes('/satellite/'));
  expect(page.sat, "no frame with Satellite's page in flyout.html");
  // as the mod has it on screen: the box (85 % of a 2560x1440 picture) and in use
  await post(page, 'box', { x: 192, y: 108, w: 2176, h: 1224, opacity: 0.9 });
  await post(page, 'state', 'live');
  await wait(200);
  return page;
}

// The flyout's 'keys' message, as Flyout.RelayKeys sends it once a frame.
const keys = (page, k, t = '', mods = {}) => post(page, 'keys', Object.assign({ k, s: false, c: false, a: false, t }, mods));
const search = (page) => page.sat.evaluate(() => {
  const find = document.getElementById('find');
  return { value: find.value, focused: document.activeElement === find };
});
const shut = (page) => page.sat.evaluate(() =>
  ['panel', 'findClear', 'mapMenu'].filter((id) => { const el = document.getElementById(id); return el && !el.hidden; }));
const satFrame = (page) => page.frames().find((f) => f.url().includes('/satellite/'));
const helloAgain = (page) =>
  page.waitForFunction(() => window.__test.sent.some((m) => m.startsWith('flyout:hello')), { timeout: 15000 });

// Satellite's menu open on one of its tabs (presets, settings...)
async function openTab(page, tab) {
  if ((await shut(page)).indexOf('panel') < 0) await page.sat.click('#options');
  await wait(200);
  await page.sat.click(`#panel button[data-tab="${tab}"]`);
  await wait(200);
}
// Satellite's page in the flyout loaded again with these saved settings
async function reloadWith(page, prefs) {
  await clearSent(page);
  await page.evaluate((p) => {
    localStorage.setItem('livemap', JSON.stringify(p));
    document.getElementById('satellite').contentWindow.location.reload();
  }, prefs);
  await helloAgain(page);
  await wait(500);
  page.sat = satFrame(page);
}
// the adapter's question on screen, or null
const question = (page) => page.sat.evaluate(() => {
  const d = document.getElementById('ovDialog');
  if (!d) return null;
  const input = d.querySelector('input');
  const note = d.querySelector(':scope > div > small');
  return {
    text: d.querySelector('p').textContent, note: note ? note.textContent : '', field: input ? input.value : null,
    focused: !!input && document.activeElement === input, items: [...d.querySelectorAll('.ovFiles button > span')].map((x) => x.textContent),
  };
});
// the player's own presets as Satellite saved them (the top document has the same origin, so the same storage)
const myPresets = (page) => page.evaluate(() => (JSON.parse(localStorage.getItem('livemap') || '{}').myPresets || []).map((p) => p.name));

// frames drawn per second over a while
async function rate(target, ms) {
  await target.evaluate(() => window.SatelliteOverlayKit.takeStats());
  await wait(ms);
  const s = await target.evaluate(() => window.SatelliteOverlayKit.takeStats());
  return (s.frames + s.parkedFrames) / (ms / 1000);
}

function request(base, where, { method = 'GET', headers = {}, body } = {}) {
  const url = new URL(where, base);
  return new Promise((resolve, reject) => {
    const req = http.request({ host: url.hostname, port: url.port, path: url.pathname + url.search, method, headers }, (res) => {
      let body = '';
      res.setEncoding('utf8');
      res.on('data', (d) => { body += d; });
      res.on('end', () => resolve({ status: res.statusCode, headers: res.headers, body }));
    });
    req.on('error', reject);
    req.end(body);
  });
}

// ---- the proxy -----------------------------------------------------------------------------------------------------

check('proxy: puts the adapters in the page', async () => {
  const mini = await request(origin, '/satellite/?ov=mini');
  expect(mini.status === 200, 'the minimap page answered ' + mini.status);
  const at = (s) => mini.body.indexOf(s);
  expect(at('<script>window.SatelliteOverlay={') >= 0, 'no page config in the minimap page');
  expect(at('window.SatelliteOverlay=') < at('adapter-common.js?v=test'), 'the config comes after the adapters');
  expect(at('adapter-common.js?v=test') < at('adapter-mini.js?v=test'), 'adapter-common.js missing or after adapter-mini.js');
  expect(at('adapter-mini.js?v=test') < at('</head>'), 'the adapters are not in the head');
  expect(/no-store/.test(mini.headers['cache-control'] || ''), 'the page with the adapters may be cached: ' + mini.headers['cache-control']);
  const panel = await request(origin, '/satellite/?ov=panel');
  expect(panel.body.includes('adapter-panel.js?v=test') && !panel.body.includes('adapter-mini.js'), "the flyout's page has the wrong adapter");
  const plain = await request(origin, '/satellite/');
  expect(plain.status === 200 && !plain.body.includes('window.SatelliteOverlay'), 'the page without ?ov= got the adapters');
  // Satellite's Live map (./) and Raid history (raids/) links drop ?ov=panel; iframe loads still get the panel adapter
  const iframeLive = await request(origin, '/satellite/', { headers: { 'Sec-Fetch-Dest': 'iframe' } });
  expect(iframeLive.status === 200 && iframeLive.body.includes('adapter-panel.js?v=test'), 'iframe /satellite/ missed the panel adapter');
  const iframeRaids = await request(origin, '/satellite/raids/', { headers: { 'Sec-Fetch-Dest': 'iframe' } });
  expect(iframeRaids.status === 200 && iframeRaids.body.includes('adapter-panel.js?v=test'), 'iframe /satellite/raids/ missed the panel adapter');
  // Injected pages never pass conditional cache headers upstream or relay ETag back
  const revalidated = await request(origin, '/satellite/?ov=mini', { headers: { 'If-None-Match': '"test-index"' } });
  expect(revalidated.status === 200 && revalidated.body.includes('adapter-mini.js?v=test') && !revalidated.headers.etag,
    'injected page honored conditional cache or leaked ETag: ' + revalidated.status + ' ' + revalidated.headers.etag);
  const asset = await request(origin, '/ov/adapter-common.js');
  expect(asset.status === 200 && /javascript/.test(asset.headers['content-type'] || ''), 'adapter-common.js: ' + asset.status + ' ' + asset.headers['content-type']);
  expect((await request(origin, '/ov/nothing.js')).status === 404, 'a file the mod lacks is not 404');
});

check('proxy: refuses other sites, hosts, paths and methods', async () => {
  const status = async (path, options) => (await request(origin, path, options)).status;
  expect(await status('/satellite/', { headers: { 'Sec-Fetch-Site': 'same-origin', Origin: origin } }) === 200, 'its own page was refused');
  expect(await status('/satellite/', { headers: { 'Sec-Fetch-Site': 'cross-site' } }) === 403, 'a request from another site was let through');
  expect(await status('/satellite/', { headers: { 'Sec-Fetch-Site': 'same-site' } }) === 403, 'a request from a sibling site was let through');
  expect(await status('/satellite/', { headers: { Origin: 'http://example.com' } }) === 403, 'a foreign Origin was let through');
  const port = new URL(origin).port;
  // (.NET's listener answers a Host it doesn't serve with 400 itself; the game's Mono one reaches the proxy's 403)
  const rebound = await status('/satellite/', { headers: { Host: 'example.com:' + port } });
  expect(rebound === 403 || rebound === 400, 'a foreign Host was answered ' + rebound);
  expect(await status('/elsewhere') === 403, 'a path outside /satellite/ and /ov/ was not refused');
  expect(await status('/satellite/', { method: 'DELETE' }) === 405, 'DELETE was not refused');
});

check('proxy: a page when the server is down', async () => {
  const down = await request(deadOrigin, '/satellite/?ov=mini');
  expect(down.status === 503, 'answered ' + down.status);
  expect(down.body.includes('Satellite is not reachable'), 'not the "not reachable" page');
  expect(down.body.includes('location.reload()'), 'the page does not reload itself');
});

// ---- the minimap ---------------------------------------------------------------------------------------------------

const box = (page) => page.evaluate(() => {
  const stage = document.getElementById('stage'), r = stage.getBoundingClientRect(), cs = getComputedStyle(stage);
  const others = [...document.body.children].filter((el) => el !== stage && getComputedStyle(el).display !== 'none');
  return {
    rect: [r.left, r.top, r.width, r.height].map(Math.round), visibility: cs.visibility, radius: cs.borderTopLeftRadius,
    border: cs.borderTopWidth, colour: cs.borderTopColor, others: others.map((el) => el.id || el.tagName),
    shape: window.__test.shapes[window.__test.shapes.length - 1],
  };
});

check('minimap: the adapter is up and only the box shows', async ({ context }) => {
  const page = await openMini(context);
  const hello = (await sent(page)).filter((m) => m.startsWith('minimap:hello'));
  expect(json(hello) === json(['minimap:hello']), "the adapter says Satellite's page lacks something: " + json(hello));
  let b = await box(page);
  expect(b.visibility === 'hidden', 'shown before the mod says live: ' + b.visibility);
  await post(page, 'state', 'live');
  await wait(200);
  b = await box(page);
  expect(b.visibility === 'visible', 'not shown when live');
  expect(json(b.rect) === json([2560 - 10 - 275, 10, 275, 275]), 'the box is at ' + json(b.rect));
  expect(b.others.length === 0, 'more than the map shows: ' + json(b.others));
  expect(json(b.shape) === json(['stage']), 'the window is not cut to the box: ' + json(b.shape));
  expect(b.border === '4px' && b.colour.startsWith('rgba(255, 0, 0, 0.5'), 'border ' + b.border + ' ' + b.colour);
  const html = await page.evaluate(() => getComputedStyle(document.documentElement).backgroundColor);
  expect(html === 'rgba(0, 0, 0, 0)', 'the page behind the box is not transparent: ' + html);
  await post(page, 'box', { circle: true, corner: 'BottomLeft', size: 400, x: 30, y: 60, border: 2, borderColor: '#7B9CFF8C' });
  await wait(200);
  b = await box(page);
  expect(json(b.rect) === json([30, 1440 - 60 - 400, 400, 400]), 'the moved box is at ' + json(b.rect));
  expect(b.radius === '50%', 'not a circle: ' + b.radius);
  expect(b.border === '2px' && b.colour.startsWith('rgba(123, 156, 255, 0.5'), 'border ' + b.border + ' ' + b.colour);
  await post(page, 'state', 'parked');
  await wait(100);
  expect((await box(page)).visibility === 'hidden', 'still shown when parked');
  noPageErrors(page);
});

check("minimap: zoom at the mod's spans", async ({ context }) => {
  const page = await openMini(context);
  const sliders = () => page.evaluate(() => [document.getElementById('optSpanIn').value, document.getElementById('optSpanOut').value]);
  expect(json(await sliders()) === json(['-80', '-250']), 'the spans at load are ' + json(await sliders()));
  await post(page, 'spans', { in: 50, out: 300 });
  await wait(100);
  expect(json(await sliders()) === json(['-50', '-300']), 'the spans after a zoom key are ' + json(await sliders()));
  noPageErrors(page);
});

check("minimap: the flyout's settings, read only, reloaded on a real change", async ({ context }) => {
  // the flyout's saved settings, as Satellite in the flyout would have left them
  const flyout = await context.newPage();
  await flyout.goto(origin + '/ov/adapter-common.js');
  const seeded = json({ textScale: 1.3, zoom: 0.9, keepZoom: true, autoZoom: false, spanIn: 30, spanOut: 600, panel: true, lang: 'en' });
  await flyout.evaluate((s) => localStorage.setItem('livemap', s), seeded);
  const page = await openMini(context);
  await post(page, 'state', 'live');
  await wait(1500);
  const seen = await page.evaluate(() => JSON.parse(localStorage.getItem('livemap')));
  expect(seen.textScale === 1.3, "the flyout's own setting is not seen: textScale " + seen.textScale);
  expect(seen.autoZoom === true && seen.keepZoom === false && seen.panel === false && seen.follow === true, "the minimap's own settings are not on top: " + json(seen));
  expect(seen.spanIn === 80 && seen.spanOut === 250, 'the spans are not the mod\'s: ' + seen.spanIn + '/' + seen.spanOut);
  expect(await flyout.evaluate(() => localStorage.getItem('livemap')) === seeded, 'the minimap wrote to the saved settings');
  expect(await flyout.evaluate(() => Object.keys(localStorage).join()) === 'livemap', 'the minimap saved something else');
  // a zoom in the flyout is no reason to reload; a real setting is
  const before = page.loads;
  await flyout.evaluate(() => { const p = JSON.parse(localStorage.getItem('livemap')); p.zoom = 0.2; localStorage.setItem('livemap', JSON.stringify(p)); });
  await wait(1800);
  expect(page.loads === before, 'a zoom in the flyout reloaded the minimap');
  await flyout.evaluate(() => { const p = JSON.parse(localStorage.getItem('livemap')); p.textScale = 1.1; localStorage.setItem('livemap', JSON.stringify(p)); });
  for (let i = 0; i < 40 && page.loads === before; i++) await wait(250);
  expect(page.loads === before + 1, 'a changed setting in the flyout did not reload the minimap');
});

check('minimap: follows its own game, not the one picked in the flyout', async ({ context }) => {
  // the flyout set to show a friend's game (Satellite's player list): the minimap still follows this game's own
  const flyout = await context.newPage();
  await flyout.goto(origin + '/ov/adapter-common.js');
  await flyout.evaluate(() => localStorage.setItem('livemap', JSON.stringify({ player: { sid: 'aaaaaaaaaaaaaaaaaaaaaaaa', name: 'Friend' } })));
  const page = await openMini(context);
  const streams = await page.evaluate(() => window.__streams.slice());
  expect(streams.length > 0, 'the minimap opened no stream');
  const strays = streams.filter((url) => !url.includes('session=' + OWN_SESSION));
  expect(strays.length === 0, 'the minimap streamed another game: ' + json(strays));
  noPageErrors(page);
});

check('minimap: frame rate cap and redraws while hidden', async ({ context }) => {
  const page = await openMini(context);
  const parked = await rate(page, 3000);
  expect(parked >= 2 && parked <= 5.5, 'parked at the default 4/s it drew ' + parked.toFixed(1) + '/s');
  await post(page, 'state', 'live');
  const live = await rate(page, 2000);
  expect(live >= 15 && live <= 32, 'live with a cap of 30 it drew ' + live.toFixed(1) + '/s');
  noPageErrors(page);
});

check('minimap: resizes and rescales shape on viewport and DPI changes', async ({ context }) => {
  const page = await openMini(context);
  await post(page, 'state', 'live');
  await wait(150);
  const shapeCount = () => page.evaluate(() => window.__test.shapes.length);
  const before = await shapeCount();
  await page.setViewport({ width: 1920, height: 1080, deviceScaleFactor: 1 });
  await wait(200);
  expect((await shapeCount()) > before, 'viewport resize did not re-apply setShape');
  let b = await box(page);
  expect(json(b.rect) === json([1920 - 10 - 275, 10, 275, 275]), 'after resize the box is at ' + json(b.rect));
  const afterResize = await shapeCount();
  await page.setViewport({ width: 1280, height: 720, deviceScaleFactor: 2 });
  await wait(200);
  expect((await shapeCount()) > afterResize, 'DPI change did not re-apply setShape');
  b = await box(page);
  // 275 screen px at DPR 2 = 138 CSS px, 10 screen px = 5 CSS px
  expect(json(b.rect) === json([1280 - 5 - 138, 5, 138, 138]), 'after DPR 2 the box is at ' + json(b.rect));
  noPageErrors(page);
});

// ---- the flyout ----------------------------------------------------------------------------------------------------

check('flyout: the adapter is up, in the box', async ({ context }) => {
  const page = await openFlyout(context);
  const hello = (await sent(page)).filter((m) => m.startsWith('flyout:hello'));
  expect(json(hello) === json(['flyout:hello']), "the adapter says Satellite's page lacks something: " + json(hello));
  const frame = await page.evaluate(() => {
    const el = document.getElementById('satellite'), r = el.getBoundingClientRect();
    return { rect: [r.left, r.top, r.width, r.height].map(Math.round), opacity: el.style.opacity };
  });
  expect(json(frame.rect) === json([192, 108, 2176, 1224]), 'the iframe is at ' + json(frame.rect));
  expect(frame.opacity === '0.9', 'opacity ' + frame.opacity);
  noPageErrors(page);
});

check('flyout: keys, typing and closing', async ({ context }) => {
  const page = await openFlyout(context);
  await clearSent(page);
  await keys(page, [['d', 'Slash'], ['u', 'Slash']], '/');
  await wait(100);
  let s = await search(page);
  expect(s.focused && s.value === '', "'/' did not open the search, or was typed: " + json(s));
  expect((await sent(page)).includes('flyout:typing'), 'the mod was not told a text field has the focus');
  await keys(page, [['d', 'KeyL']], 'l');
  await keys(page, [['u', 'KeyL'], ['d', 'KeyA']], 'a');
  await keys(page, [['d', 'KeyB']], 'b');
  await keys(page, [['d', 'Backspace']], '\b');
  await keys(page, [], '\b'); // Windows repeating the held key: text only
  await keys(page, [['d', 'KeyM']], 'm');
  await keys(page, [['d', 'Home']]);
  await keys(page, [], 'x');
  await keys(page, [['d', 'End']]);
  await keys(page, [], 'Я');
  await wait(100);
  s = await search(page);
  expect(s.value === 'xlmЯ', 'typed "' + s.value + '", wanted "xlmЯ"');
  expect(!(await sent(page)).includes('flyout:close'), 'the flyout key closed the flyout while typing');
  // Esc is Satellite's while it has something open (the search, the menu); then it closes the flyout
  let closedAfter = 0;
  for (let i = 1; i <= 6 && !closedAfter; i++) {
    await keys(page, [['d', 'Escape']]);
    await wait(150);
    if ((await sent(page)).includes('flyout:close')) {
      closedAfter = i;
      const open = await shut(page);
      expect(open.length === 0, 'Esc closed the flyout over ' + json(open));
    }
  }
  expect(closedAfter > 1, closedAfter ? 'the first Esc closed the flyout out of the search box' : 'Esc never closed the flyout');
  await clearSent(page);
  await keys(page, [['d', 'KeyM']], 'm');
  await wait(100);
  expect((await sent(page)).includes('flyout:close'), 'the flyout key did not close the flyout');
  // put away while typing: the next use starts with the flyout key closing again
  await keys(page, [['d', 'Slash']], '/');
  await keys(page, [], 'q');
  await post(page, 'state', 'parked');
  await wait(100);
  expect(!(await search(page)).focused, 'the search box kept the focus when parked');
  noPageErrors(page);
});

check('flyout: AltGr types, Ctrl or Alt alone does not', async ({ context }) => {
  const page = await openFlyout(context);
  await keys(page, [['d', 'Slash']], '/');
  await keys(page, [['d', 'KeyA']], 'a');
  await keys(page, [['d', 'KeyL']], 'ł', { c: true, a: true }); // AltGr+L, Polish
  await keys(page, [['d', 'KeyQ']], '@', { c: true, a: true }); // AltGr+Q, German
  await keys(page, [['d', 'KeyV']], '', { c: true });
  await keys(page, [['d', 'KeyX']], 'x', { a: true });
  await wait(100);
  const s = await search(page);
  expect(s.value === 'ał@', 'typed "' + s.value + '", wanted "ał@"');
  noPageErrors(page);
});

check('flyout: clicks, a checkbox, the map picker and a changed key', async ({ context }) => {
  const page = await openFlyout(context);
  if ((await shut(page)).indexOf('panel') < 0) await page.sat.click('#options');
  await wait(200);
  const handle = await page.sat.evaluateHandle(() => [...document.querySelectorAll('#panel input[type=checkbox]')]
    .find((el) => { const r = el.getBoundingClientRect(); return r.width > 0 && r.height > 0; }) || null);
  const checkbox = handle.asElement();
  expect(checkbox, "no checkbox shows in Satellite's menu");
  await clearSent(page);
  await checkbox.click();
  await wait(150);
  expect((await sent(page)).includes('flyout:press'), 'a click was not reported');
  await keys(page, [['d', 'KeyM']], 'm');
  await wait(100);
  expect((await sent(page)).includes('flyout:close'), 'after a click on a checkbox the flyout key did not close the flyout');
  await clearSent(page);
  await page.sat.evaluate(() => document.getElementById('mapBtn').click());
  await wait(200);
  expect((await shut(page)).includes('mapMenu'), 'the map picker did not open');
  await keys(page, [['d', 'Escape']]);
  await wait(150);
  expect(!(await shut(page)).includes('mapMenu'), 'Esc did not close the map picker');
  expect(!(await sent(page)).includes('flyout:close'), 'Esc closed the flyout over the map picker');
  // the flyout key set to N in F12: M is Satellite's again, N closes
  await post(page, 'config', { mode: 'panel', key: { code: 'KeyN', ctrl: false, shift: false, alt: false } });
  await page.sat.evaluate(() => document.activeElement && document.activeElement.blur());
  await clearSent(page);
  await keys(page, [['d', 'KeyN']], 'n');
  await wait(100);
  expect((await sent(page)).includes('flyout:close'), 'the changed flyout key did not close the flyout');
  noPageErrors(page);
});

check('flyout: Esc closes a loot or container card before the flyout', async ({ context }) => {
  const page = await openFlyout(context);
  await clearSent(page);
  // As Satellite 1.1.0's openSpawnCard puts a loot spawn's or container's card on the page, and its keydown closes it.
  await page.sat.evaluate(() => {
    const card = document.createElement('div');
    card.className = 'spawnCard';
    document.body.appendChild(card);
    const close = (e) => {
      if (e.key !== 'Escape') return;
      card.remove();
      e.preventDefault();
      window.removeEventListener('keydown', close);
    };
    window.addEventListener('keydown', close);
  });
  await keys(page, [['d', 'Escape']]);
  await wait(150);
  expect(!(await page.sat.evaluate(() => !!document.querySelector('.spawnCard'))), 'Esc did not reach Satellite to close the loot card');
  expect(!(await sent(page)).includes('flyout:close'), 'Esc closed the flyout over the loot card');
  await keys(page, [['d', 'Escape']]);
  await wait(150);
  expect((await sent(page)).includes('flyout:close'), 'Esc did not close the flyout once the loot card was gone');
  noPageErrors(page);
});

check("flyout: Satellite's fullscreen stays", async ({ context }) => {
  const page = await openFlyout(context);
  await clearSent(page);
  const button = await page.sat.evaluate(() => {
    const full = document.getElementById('full');
    return full ? (full.hidden ? 'hidden' : 'shown') : 'missing';
  });
  expect(button === 'shown', 'the fullscreen button is ' + button);
  await keys(page, [['d', 'KeyF'], ['u', 'KeyF']], 'f');
  await wait(200);
  expect(!(await sent(page)).includes('flyout:close'), 'F closed the flyout');
  noPageErrors(page);
});

check('flyout: Satellite reloading itself', async ({ context }) => {
  const page = await openFlyout(context);
  await clearSent(page);
  await page.sat.evaluate(() => location.reload());
  await page.waitForFunction(() => window.__test.sent.some((m) => m.startsWith('flyout:hello')), { timeout: 15000 });
  await wait(500);
  const counts = await page.evaluate(() => ['keys', 'state', 'config', 'drawing', 'floor'].map((c) => window.__test.count(c)));
  expect(json(counts) === json([1, 1, 1, 1, 1]), "the old page's handlers live on (keys, state, config, drawing, floor): " + json(counts));
  noPageErrors(page);
});

check('flyout: navigating to Raid history and back keeps the adapter', async ({ context }) => {
  const page = await openFlyout(context);
  await clearSent(page);
  // Real anchor click on Satellite's Raid history link (href="raids/", drops ?ov=panel)
  await page.sat.evaluate(() => document.getElementById('histRaids').click());
  await helloAgain(page);
  await wait(400);
  page.sat = satFrame(page);
  expect(page.sat && page.sat.url().includes('/satellite/raids/'), 'did not navigate to Raid history: ' + (page.sat && page.sat.url()));
  let counts = await page.evaluate(() => ['keys', 'state', 'config', 'drawing', 'floor'].map((c) => window.__test.count(c)));
  expect(json(counts) === json([1, 1, 1, 1, 1]), 'handlers after Raid history nav: ' + json(counts));
  // On Raid history's replay map (body.hpMap), first Esc belongs to Satellite before closing the flyout
  await clearSent(page);
  await page.sat.evaluate(() => {
    document.body.classList.add('hpMap');
    const close = (e) => {
      if (e.key !== 'Escape') return;
      document.body.classList.remove('hpMap');
      window.removeEventListener('keydown', close);
    };
    window.addEventListener('keydown', close);
  });
  await keys(page, [['d', 'Escape']]);
  await wait(150);
  expect(!(await page.sat.evaluate(() => document.body.classList.contains('hpMap'))), 'Esc did not reach Satellite to close replay map');
  expect(!(await sent(page)).includes('flyout:close'), 'Esc closed the flyout over the replay map');
  await keys(page, [['d', 'Escape']]);
  await wait(150);
  expect((await sent(page)).includes('flyout:close'), 'Esc did not close the flyout once replay map was closed');
  // Click Live map link (href="./", drops ?ov=panel): adapter stays attached back on Live map too
  await clearSent(page);
  await page.sat.evaluate(() => document.getElementById('modeLive').click());
  await helloAgain(page);
  await wait(400);
  page.sat = satFrame(page);
  expect(page.sat && /\/satellite\/$/.test(page.sat.url()), 'did not navigate back to Live map: ' + (page.sat && page.sat.url()));
  counts = await page.evaluate(() => ['keys', 'state', 'config', 'drawing', 'floor'].map((c) => window.__test.count(c)));
  expect(json(counts) === json([1, 1, 1, 1, 1]), 'handlers after Live map nav: ' + json(counts));
  const stats = await page.evaluate(() => window.__test.requests.stats && window.__test.requests.stats());
  expect(stats && JSON.parse(stats).visibility, 'stats responder missing after Live map nav: ' + stats);
  noPageErrors(page);
});

check('flyout: NumpadEnter confirms a dialog', async ({ context }) => {
  const page = await openFlyout(context);
  await openTab(page, 'presets');
  await page.sat.click('#presetSave');
  await wait(150);
  await keys(page, [], 'NumPreset');
  await keys(page, [['d', 'NumpadEnter']]);
  await wait(300);
  expect(!(await question(page)), 'NumpadEnter left the question up');
  expect(json(await myPresets(page)) === json(['NumPreset']), 'NumpadEnter did not save preset: ' + json(await myPresets(page)));
  noPageErrors(page);
});

// The test host has no maps (Satellite's api/maps answers 404), so no building's floors show: these checks see which
// of Satellite's floor controls the adapter presses, not the floor drawn.
check("flyout: floor keys press Satellite's floor arrows, and their floor goes when put away", async ({ context }) => {
  const page = await openFlyout(context);
  const pressed = () => page.sat.evaluate(() => window.__floor.splice(0));
  await page.sat.evaluate(() => {
    window.__floor = [];
    // (as Satellite has it while a building's floor is shown)
    document.getElementById('floorBadge').hidden = false;
    for (const id of ['floorUp', 'floorDown', 'floorText']) {
      const el = document.getElementById(id);
      // (an arrow is disabled while there's no floor that way; with no map there's no telling)
      el.disabled = false;
      el.addEventListener('click', (e) => window.__floor.push(id + (e.isTrusted ? ' by the player' : '')));
    }
  });
  await post(page, 'floor', 'up');
  await post(page, 'floor', 'down');
  let got = await pressed();
  expect(json(got) === json(['floorUp', 'floorDown']), 'the floor keys pressed ' + json(got));
  await post(page, 'state', 'parked');
  await wait(100);
  got = await pressed();
  expect(json(got) === json(['floorText']), "put away after the floor keys, Satellite's own floor was not asked back: " + json(got));
  await post(page, 'state', 'live');
  await post(page, 'state', 'parked');
  await wait(100);
  got = await pressed();
  expect(got.length === 0, 'put away again without the floor keys: ' + json(got));
  // a floor then picked with Satellite's own badge or its ] key is kept
  await post(page, 'state', 'live');
  await post(page, 'floor', 'up');
  await page.sat.click('#floorDown');
  await post(page, 'state', 'parked');
  await wait(100);
  got = await pressed();
  expect(json(got) === json(['floorUp', 'floorDown by the player']), "a floor picked with Satellite's badge was dropped: " + json(got));
  await post(page, 'state', 'live');
  await post(page, 'floor', 'down');
  await keys(page, [['d', 'BracketRight'], ['u', 'BracketRight']], ']');
  await post(page, 'state', 'parked');
  await wait(100);
  got = await pressed();
  expect(json(got) === json(['floorDown']), "a floor picked with Satellite's ] key was dropped: " + json(got));
  noPageErrors(page);
});

check('flyout: floor down from the lowest floor is the map from above, and up goes back in', async ({ context }) => {
  const page = await openFlyout(context);
  const pressed = () => page.sat.evaluate(() => window.__floor.splice(0));
  const marked = () => page.evaluate(() => localStorage.getItem('satelliteOverlay.floorAbove'));
  const saved = () => page.evaluate(() => JSON.parse(localStorage.getItem('livemap') || '{}').floor);
  const pressOpenSaved = () => page.evaluate(() => JSON.parse(localStorage.getItem('livemap') || '{}').pressOpen);
  // Satellite's Floor setting as a map with floors lists it, on Auto; the player's own floor shown, the lowest
  await page.sat.evaluate(() => {
    window.__floor = [];
    window.__pressOpen = [];
    const pick = document.getElementById('optFloor');
    for (const v of ['auto', '0', '2', '1']) { const o = document.createElement('option'); o.value = v; pick.appendChild(o); }
    pick.value = 'auto';
    pick.addEventListener('change', () => window.__floor.push('optFloor ' + pick.value));
    const po = document.getElementById('optPressOpen');
    po.addEventListener('change', () => window.__pressOpen.push(po.checked));
    document.getElementById('floorBadge').hidden = false;
    document.getElementById('floorDown').disabled = true;
    for (const id of ['floorUp', 'floorDown', 'floorText']) document.getElementById(id).addEventListener('click', () => window.__floor.push(id));
  });
  await post(page, 'floor', 'down');
  let got = await pressed();
  expect(json(got) === json(['optFloor 0']), 'down from the lowest floor: ' + json(got));
  expect((await marked()) === 'auto', 'the setting to put back was not kept: ' + json(await marked()));
  // a building pressed open is closed too (optPressOpen bounced off and back on, without writing pressOpen:false)
  let poSeq = await page.sat.evaluate(() => window.__pressOpen.splice(0));
  expect(json(poSeq) === json([false, true]), 'down from the lowest floor did not clear a clicked building: ' + json(poSeq));
  expect((await pressOpenSaved()) !== false, 'clearing a clicked building saved pressOpen:false');
  // Satellite then shows the map from above, with no floor badge: down again does nothing
  await page.sat.evaluate(() => { document.getElementById('floorBadge').hidden = true; });
  await post(page, 'floor', 'down');
  got = await pressed();
  expect(got.length === 0, 'down from above: ' + json(got));
  // up: the setting back, and once Satellite shows the building again (on the player's floor, two over the lowest),
  // its lowest floor
  await page.sat.evaluate(() => {
    let over = 2;
    const down = document.getElementById('floorDown');
    down.disabled = false;
    down.addEventListener('click', () => { if (--over === 0) down.disabled = true; });
  });
  await post(page, 'floor', 'up');
  await page.sat.evaluate(() => setTimeout(() => { document.getElementById('floorBadge').hidden = false; }, 150));
  await wait(400);
  got = await pressed();
  expect(json(got) === json(['optFloor auto', 'floorDown', 'floorDown']), 'up from above: ' + json(got));
  expect((await marked()) === null, 'the setting put back is still marked to put back');
  await post(page, 'state', 'parked');
  await wait(100);
  got = await pressed();
  expect(json(got) === json(['floorText']), "put away, Satellite's own floor was not asked back: " + json(got));
  // put away while above: the setting back
  await post(page, 'state', 'live');
  await post(page, 'floor', 'down');
  await post(page, 'state', 'parked');
  await wait(100);
  got = await pressed();
  expect(json(got) === json(['optFloor 0', 'optFloor auto', 'floorText']), 'put away from above: ' + json(got));
  expect((await marked()) === null && (await saved()) === 'auto', 'put away from above, Satellite saved ' + json(await saved()));
  // the player's own setting "From above" (a building pressed open shows a floor): closes the clicked building back
  // to From above without touching optFloor or marking floorAbove
  await page.sat.evaluate(() => { document.getElementById('optFloor').value = '0'; window.__pressOpen.length = 0; });
  await post(page, 'state', 'live');
  await post(page, 'floor', 'down');
  got = await pressed();
  poSeq = await page.sat.evaluate(() => window.__pressOpen.splice(0));
  expect(got.length === 0 && (await marked()) === null, 'down with From above touched optFloor: ' + json(got));
  expect(json(poSeq) === json([false, true]), 'down with From above did not close the clicked building: ' + json(poSeq));
  // the page gone while above (the game shut with the flyout up): the setting is put back as it loads again
  await page.evaluate(() => localStorage.setItem('satelliteOverlay.floorAbove', '2'));
  await reloadWith(page, { floor: 0 });
  expect((await saved()) === 2 && (await marked()) === null, 'loaded again after above, the setting is ' + json(await saved()));
  noPageErrors(page);
});

check('flyout: side buttons that are floor keys never reach the map', async ({ context }) => {
  const page = await openFlyout(context);
  // a spot of the map, in the top page's pixels
  const frame = await (await page.$('#satellite')).boundingBox();
  const spot = await page.sat.evaluate(() => {
    const stage = document.getElementById('stage');
    for (let y = 0.5; y < 0.95; y += 0.05) {
      for (let x = 0.5; x < 0.95; x += 0.05) {
        const px = innerWidth * x, py = innerHeight * y;
        if (stage.contains(document.elementFromPoint(px, py))) return [px, py];
      }
    }
    return null;
  });
  expect(spot, "no spot of Satellite's map is free to press");
  await page.sat.evaluate(() => {
    window.__stage = [];
    for (const type of ['pointerdown', 'pointerup', 'mousedown', 'mouseup', 'auxclick']) {
      document.getElementById('stage').addEventListener(type, (e) => {
        window.__stage.push(type + ' ' + e.button);
        // a back button that reaches the page takes it back, and the check with it
        if (type === 'mouseup' && e.button === 3) e.preventDefault();
      });
    }
  });
  const press = async (button) => {
    await page.mouse.move(frame.x + spot[0], frame.y + spot[1]);
    await page.mouse.down({ button });
    await page.mouse.up({ button });
    await wait(100);
    return page.sat.evaluate(() => window.__stage.splice(0));
  };
  const where = page.sat.url();
  let got = await press('back');
  got = got.concat(await press('forward'));
  expect(got.length === 0, 'the side buttons reached the map: ' + json(got));
  expect(page.sat.url() === where && !page.sat.detached, 'a side button took the page elsewhere');
  got = await press('middle');
  expect(got.includes('pointerdown 1'), 'the middle button, no floor key, did not reach the map: ' + json(got));
  // floor keys set to keyboard keys in F12: the side buttons are the page's again
  await post(page, 'config', { mode: 'panel', key: { code: 'KeyM', ctrl: false, shift: false, alt: false }, floorButtons: [] });
  got = await press('back');
  expect(got.includes('pointerdown 3'), 'with no side button a floor key, the back button did not reach the map: ' + json(got));
  noPageErrors(page);
});

check('flyout: questions in the page: a preset saved, written over and deleted', async ({ context }) => {
  const page = await openFlyout(context);
  await openTab(page, 'presets');
  await clearSent(page);
  await page.sat.click('#presetSave');
  await wait(150);
  let q = await question(page);
  expect(q && q.field === '' && q.focused, "Save didn't ask for a name in the page: " + json(q));
  expect((await sent(page)).includes('flyout:typing'), 'the mod was not told the name field has the focus');
  await keys(page, [], 'Raid A');
  await keys(page, [['d', 'Enter']]);
  await wait(300);
  expect(!(await question(page)), 'Enter left the question up');
  expect(json(await myPresets(page)) === json(['Raid A']), 'the preset was not saved: ' + json(await myPresets(page)));
  expect((await page.sat.evaluate(() => document.getElementById('myPresetList').textContent)).includes('Raid A'), 'the new preset is not listed');
  expect((await sent(page)).includes('flyout:not typing'), 'the mod was not told the name field is gone');
  // the same name again: Satellite asks whether to put the switches in that one; OK by mouse
  await page.sat.click('#presetSave');
  await wait(150);
  await keys(page, [], 'raid a');
  await keys(page, [['d', 'Enter']]);
  await wait(200);
  q = await question(page);
  expect(q && q.field === null && q.text.includes('Raid A'), 'no question whether to write over Raid A: ' + json(q));
  await page.sat.click('#ovDialog .ovOk');
  await wait(300);
  expect(json(await myPresets(page)) === json(['raid a']), 'not written over: ' + json(await myPresets(page)));
  // deleting it: Esc declines, and closes neither Satellite's menu nor the flyout; OK deletes
  await clearSent(page);
  await page.sat.click('#myPresetList .presetDel');
  await wait(150);
  expect(((await question(page)) || { text: '' }).text.includes('raid a'), 'Delete asked nothing');
  await keys(page, [['d', 'Escape']]);
  await wait(150);
  expect(!(await question(page)) && json(await myPresets(page)) === json(['raid a']), 'Esc did not decline');
  expect(!(await sent(page)).includes('flyout:close'), 'Esc closed the flyout instead of the question');
  expect((await shut(page)).includes('panel'), "Esc closed Satellite's menu instead of the question");
  await page.sat.click('#myPresetList .presetDel');
  await wait(150);
  await page.sat.click('#ovDialog .ovOk');
  await wait(300);
  expect(json(await myPresets(page)) === json([]), 'not deleted: ' + json(await myPresets(page)));
  // put away with a question up: declined, and the flyout key closes again
  await page.sat.click('#presetSave');
  await wait(150);
  await post(page, 'state', 'parked');
  await wait(100);
  expect(!(await question(page)), 'the question stayed up when the flyout was put away');
  expect((await sent(page)).slice(-1)[0] === 'flyout:not typing', 'the mod still thinks a text field has the focus');
  noPageErrors(page);
});

check("flyout: settings exported to the mod's folder and imported from there", async ({ context }) => {
  fs.rmSync(modFolder, { recursive: true, force: true });
  const page = await openFlyout(context);
  await reloadWith(page, { myPresets: [{ name: 'Exported', patch: {} }] });
  await openTab(page, 'presets');
  await page.sat.click('#prefsExport');
  await page.sat.waitForSelector('#ovDialog', { timeout: 5000 });
  let q = await question(page);
  const file = path.join(modFolder, 'satellite-settings.json');
  expect(q.text.startsWith('Saved') && q.note === file, 'Export did not say where it saved: ' + json(q));
  const saved = JSON.parse(fs.readFileSync(file, 'utf8'));
  expect(saved.satellite === 1 && saved.prefs.myPresets[0].name === 'Exported', 'the file is not the settings: ' + json(saved).slice(0, 200));
  await page.sat.click('#ovDialog .ovOk');
  await wait(100);
  // again: never over the first one
  await page.sat.click('#prefsExport');
  await page.sat.waitForSelector('#ovDialog', { timeout: 5000 });
  q = await question(page);
  expect(q.note === path.join(modFolder, 'satellite-settings (1).json'), 'the second export: ' + json(q));
  await keys(page, [['d', 'Enter']]);
  await wait(100);
  expect(!(await question(page)), 'Enter left the message up');
  // the preset gone; Import brings it back. Only .json files are listed.
  fs.writeFileSync(path.join(modFolder, 'notes.txt'), 'not settings');
  await reloadWith(page, {});
  expect(json(await myPresets(page)) === json([]), 'the preset is still there');
  await openTab(page, 'presets');
  await page.sat.click('#prefsImport');
  await page.sat.waitForSelector('#ovDialog .ovFiles button', { timeout: 5000 });
  q = await question(page);
  expect(q.note === modFolder && json(q.items.slice().sort()) === json(['satellite-settings (1).json', 'satellite-settings.json']),
    'Import listed: ' + json(q));
  const fileButton = (name) => page.sat.evaluateHandle((n) =>
    [...document.querySelectorAll('#ovDialog .ovFiles button')].find((b) => b.firstChild.textContent === n), name);
  await clearSent(page);
  await (await fileButton('satellite-settings.json')).asElement().click();
  await helloAgain(page);
  page.sat = satFrame(page);
  // Satellite keeps the page out of sight after its own reload until a map shows, at most 3 s (its index.html)
  await page.sat.waitForFunction(() => !document.documentElement.classList.contains('swap'), { timeout: 5000 });
  expect(json(await myPresets(page)) === json(['Exported']), 'Import did not bring the settings back: ' + json(await myPresets(page)));
  // a file that isn't Satellite's settings: Satellite's own message, in the page
  fs.writeFileSync(path.join(modFolder, 'other.json'), '{"something":"else"}');
  await openTab(page, 'presets');
  await page.sat.click('#prefsImport');
  await page.sat.waitForSelector('#ovDialog .ovFiles button', { timeout: 5000 });
  await (await fileButton('other.json')).asElement().click();
  await wait(500);
  q = await question(page);
  expect(q && q.text.includes("isn't settings saved by Satellite"), 'no word that the file is not settings: ' + json(q));
  noPageErrors(page);
});

check('files: only .json files, by name, in the folder', async () => {
  fs.rmSync(modFolder, { recursive: true, force: true });
  const ask = async (what, body) => JSON.parse((await request(filesOrigin, '/files/' + what, { method: 'POST', body })).body);
  expect((await ask('list-files', '')).files.length === 0, 'a folder not made yet does not list empty');
  expect((await ask('save-file', 'run.exe\nx')).error, 'an .exe was saved');
  expect((await ask('save-file', 'CON.json\nx')).error, 'a device name was saved');
  expect((await ask('save-file', 'CON.backup.json\nx')).error, 'a dotted device name was saved');
  expect((await ask('save-file', 'no newline')).error, 'a save with no name was taken');
  const up = await ask('save-file', '..\\..\\up.json\n{"a":"ü"}');
  expect(up.path === path.join(modFolder, 'up.json'), 'a name with folders in it went elsewhere: ' + json(up));
  expect((await ask('open-file', '..\\up.json')).error, 'a path was opened');
  expect((await ask('open-file', 'gone.json')).error, 'a file not there was opened');
  const opened = await ask('open-file', 'up.json');
  expect(opened.text === '{"a":"ü"}', 'the text came back as ' + json(opened));
  fs.writeFileSync(path.join(modFolder, 'big.json'), Buffer.alloc(4 * 1024 * 1024 + 1, 32));
  expect((await ask('open-file', 'big.json')).error, 'a file over 4 MB was opened');
  fs.writeFileSync(path.join(modFolder, 'x.jsonx'), '{}');
  const list = await ask('list-files', '');
  expect(list.folder === modFolder && json(list.files.map((f) => f.name).sort()) === json(['big.json', 'up.json']), 'listed: ' + json(list));
});

check('drawing: redraws while hidden', async ({ context }) => {
  const page = await openFlyout(context);
  await post(page, 'state', 'parked');
  const parked = await rate(page.sat, 3000);
  expect(parked >= 2 && parked <= 5.5, 'parked at the default 4/s it drew ' + parked.toFixed(1) + '/s');
  await post(page, 'drawing', { hiddenFps: 0 });
  const off = await rate(page.sat, 2000);
  expect(off === 0, 'parked with redraws off it drew ' + off.toFixed(1) + '/s');
  await post(page, 'state', 'live');
  const live = await rate(page.sat, 2000);
  expect(live >= 20, 'live (no cap) it drew only ' + live.toFixed(1) + '/s');
  await post(page, 'state', 'parked');
  const again = await rate(page.sat, 2000);
  expect(again === 0, 'parked again with redraws off it drew ' + again.toFixed(1) + '/s');
  await post(page, 'drawing', { hiddenFps: 10 });
  const ten = await rate(page.sat, 2000);
  expect(ten >= 6 && ten <= 11, 'parked at 10/s it drew ' + ten.toFixed(1) + '/s');
  noPageErrors(page);
});

check('drawing: map tiles once decoded', async ({ context }) => {
  const page = await openFlyout(context);
  // Satellite marks its tiles decoding = 'async'
  const tile = () => page.sat.evaluate(() => {
    let img = document.getElementById('__tile');
    if (!img) { img = new Image(); img.id = '__tile'; img.decoding = 'async'; document.body.appendChild(img); }
    const other = new Image();
    other.decoding = 'auto';
    return [img.decoding, other.decoding];
  });
  expect(json(await tile()) === json(['async', 'auto']), 'by default (off) tiles decode ' + json(await tile()));
  await post(page, 'drawing', { syncTiles: true });
  expect(json(await tile()) === json(['sync', 'auto']), 'switched on, tiles decode ' + json(await tile()));
  await post(page, 'drawing', { syncTiles: false });
  expect(json(await tile()) === json(['async', 'auto']), 'switched off again, tiles decode ' + json(await tile()));
  noPageErrors(page);
});

// ---- running them --------------------------------------------------------------------------------------------------

(async () => {
  const chosen = checks.filter((c) => !filters.length || filters.some((f) => c.name.includes(f)));
  if (!chosen.length) { console.error('no check matches ' + json(filters)); process.exit(2); }
  const browser = await puppeteer.launch({ executablePath: edge, headless: true, args: ['--no-first-run'] });
  let failed = 0;
  for (const c of chosen) {
    const context = await browser.createBrowserContext();
    const started = Date.now();
    try {
      await Promise.race([c.fn({ context }), wait(90000).then(() => { throw new Failed('took over 90 s'); })]);
      console.log(`PASS  ${c.name} (${((Date.now() - started) / 1000).toFixed(1)} s)`);
    } catch (e) {
      failed++;
      console.log(`FAIL  ${c.name}: ${e instanceof Failed ? e.message : e.stack}`);
    } finally {
      await context.close().catch(() => {});
    }
  }
  await browser.close();
  console.log(`\n${chosen.length - failed} of ${chosen.length} checks passed`);
  process.exit(failed ? 1 : 0);
})().catch((e) => { console.error(e); process.exit(2); });
