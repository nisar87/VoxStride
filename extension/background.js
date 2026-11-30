// VoxStride browser extension — service worker.
// Connects to the VoxStride desktop app through the registered native host "com.voxstride.bridge".
// Acts only on the ACTIVE tab, only on sites the user explicitly allowed (popup), and refuses if the tab's
// origin changed since VoxStride looked at it. Never reads cookies, passwords, storage or other tabs.
const HOST = 'com.voxstride.bridge';
const PROTOCOL = 2; // 2: actions name the observation (nonce) they come from
let port = null;
let connected = false;

function setBadge(text, color) {
  chrome.action.setBadgeText({ text });
  if (color) chrome.action.setBadgeBackgroundColor({ color });
}

function connect() {
  if (port) return;
  try { port = chrome.runtime.connectNative(HOST); } catch (e) { port = null; return; }
  port.onMessage.addListener(onMessage);
  port.onDisconnect.addListener(() => {
    port = null; connected = false; setBadge('', null);
    chrome.storage.session.set({ status: 'disconnected', error: chrome.runtime.lastError ? chrome.runtime.lastError.message : '' });
  });
  const ua = navigator.userAgent.match(/(Edg|Chrome)\/[\d.]+/);
  port.postMessage({ type: 'hello', version: PROTOCOL, browser: ua ? ua[0] : 'Chromium' });
}

const originOf = url => { try { const u = new URL(url); return u.origin; } catch { return ''; } };

async function activeTab(tabId) {
  if (tabId && /^\d+$/.test(String(tabId))) { try { return await chrome.tabs.get(Number(tabId)); } catch { return null; } }
  const [t] = await chrome.tabs.query({ active: true, lastFocusedWindow: true });
  return t || null;
}

async function allowed(origin) {
  if (!/^https?:/.test(origin)) return false;
  return chrome.permissions.contains({ origins: [origin + '/*'] });
}

async function inPage(tabId, fn, args) {
  await chrome.scripting.executeScript({ target: { tabId }, files: ['voxstride-page.js'] });
  const [r] = await chrome.scripting.executeScript({ target: { tabId }, func: fn, args });
  return r ? r.result : null;
}

async function handle(op, a) {
  const tab = await activeTab(a.tabId);
  if (!tab || !tab.url || !/^https?:/.test(tab.url)) {
    if (op === 'navigate' && tab) { /* allowed below */ } else return { ok: false, error: 'no_tab' };
  }
  if (op === 'navigate') {
    const target = originOf(a.url || '');
    if (!a.url || !a.url.startsWith('https://') || !(await allowed(target))) return { ok: false, error: 'not_allowed_on_site' };
    await chrome.tabs.update(tab.id, { url: a.url });
    return { ok: true, url: a.url, verified: false };
  }
  const origin = originOf(tab.url);
  if (!(await allowed(origin))) return { ok: false, error: 'not_allowed_on_site' };
  if (a.origin && a.origin !== origin) return { ok: false, error: 'origin_changed' };
  setBadge('…', '#4F46E5');
  try {
    if (op === 'observe') {
      const page = await inPage(tab.id, m => window.__voxstride.observe(m), [Math.min(Number(a.max) || 120, 300)]);
      // keep the last few observation nonces of this tab: VoxStride may hold several observations at once (the
      // conversation and a background task), and each action names the observation it came from (U3)
      const key = 'nonces:' + tab.id;
      const prev = (await chrome.storage.session.get(key))[key] || [];
      await chrome.storage.session.set({ [key]: [page.nonce].concat(prev.filter(n => n !== page.nonce)).slice(0, 4) });
      return { ok: true, tabId: String(tab.id), page };
    }
    const known = (await chrome.storage.session.get('nonces:' + tab.id))['nonces:' + tab.id] || [];
    // an action must name one of this tab's recent observations; without one it would guess, so it is refused
    const nonce = typeof a.nonce === 'string' && known.includes(a.nonce) ? a.nonce : null;
    if (!nonce) return { ok: false, error: 'element_gone' };
    if (op === 'click') {
      const before = tab.url;
      const r = await inPage(tab.id, (n, id) => window.__voxstride.click(n, id), [nonce, String(a.elementId)]);
      // S-07: a dispatched click is not a confirmed effect; only a committed navigation is observed here
      const t = await waitForUrlChange(tab.id, before, 1000);
      return Object.assign({ url: t.url, title: t.title, verified: !!(r && r.ok) && changed(t.url, before) }, r);
    }
    if (op === 'fill') {
      const r = await inPage(tab.id, (n, id, v, e) => window.__voxstride.fill(n, id, v, e), [nonce, String(a.elementId), String(a.text || ''), !!a.enter]);
      return Object.assign({ verified: !!(r && r.ok && r.value === String(a.text || '')) }, r);
    }
    if (op === 'back') {
      const before = tab.url;
      await chrome.tabs.goBack(tab.id); // resolves when the navigation starts, not when it commits
      const t = await waitForUrlChange(tab.id, before, 5000);
      return { ok: true, url: t.url, title: t.title, verified: changed(t.url, before) }; // S-07: confirmed only if the page changed
    }
    return { ok: false, error: 'unknown_op' };
  } finally {
    setBadge(connected ? 'ON' : '', '#14B8A6');
  }
}

async function onMessage(m) {
  if (m.type === 'welcome') { connected = true; setBadge('ON', '#14B8A6'); chrome.storage.session.set({ status: 'connected', error: '' }); return; }
  if (m.type === 'error') { chrome.storage.session.set({ status: 'error', error: m.error }); return; }
  if (m.type !== 'request' || typeof m.id !== 'string') return;
  let reply;
  try { reply = await handle(m.op, m.args || {}); }
  catch (e) { reply = { ok: false, error: String(e && e.message || e).slice(0, 200) }; }
  if (port) port.postMessage(Object.assign({ id: m.id }, reply));
}

chrome.runtime.onStartup.addListener(connect);
chrome.runtime.onInstalled.addListener(connect);
chrome.alarms.create('voxstride-reconnect', { periodInMinutes: 1 });
chrome.alarms.onAlarm.addListener(a => { if (a.name === 'voxstride-reconnect' && !port) connect(); });
chrome.runtime.onMessage.addListener((msg, _sender, reply) => {
  if (msg === 'reconnect') { connect(); reply(true); }
  return false;
});
connect();

// S-07 helpers: an unknown URL (no permission for the new origin) is never treated as a confirmed change.
function changed(url, before) { return typeof url === 'string' && url.length > 0 && typeof before === 'string' && url !== before; }
async function waitForUrlChange(tabId, before, timeoutMs) {
  const end = Date.now() + timeoutMs;
  let t = await chrome.tabs.get(tabId);
  while (!changed(t.url, before) && Date.now() < end) {
    await new Promise(r => setTimeout(r, 100));
    t = await chrome.tabs.get(tabId);
  }
  return t;
}
