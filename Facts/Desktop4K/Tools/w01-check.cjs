'use strict';

// W01 protocol and viewport checks against a local isolated server.
// Does not open official hosts. Does not use the retired friend-room overlay.

const { chromium } = require('./.tools/node_modules/playwright-core');
const assert = require('node:assert/strict');
const { parseFrame } = require('./driver-frame.cjs');

const origin = process.argv[2] || 'http://127.0.0.1:5085';
const loginId = process.argv[3] || '';

function sleep(ms) {
  return new Promise((resolve) => setTimeout(resolve, ms));
}

async function openGameSocket() {
  const url = origin.replace(/^http/, 'ws') + '/4/game';
  const socket = new WebSocket(url, { headers: { Origin: origin } });
  const received = [];
  const waiters = [];
  socket.addEventListener('message', (event) => {
    const frame = parseFrame(event.data);
    received.push(frame);
    for (const waiter of waiters.splice(0)) waiter();
  });
  await new Promise((resolve, reject) => {
    socket.addEventListener('open', resolve);
    socket.addEventListener('error', () => reject(new Error('game socket failed: ' + url)));
  });
  async function until(tag, timeout = 5000) {
    const deadline = Date.now() + timeout;
    while (Date.now() < deadline) {
      const found = received.find((frame) => frame.tag === tag);
      if (found) return found;
      await Promise.race([
        new Promise((resolve) => waiters.push(resolve)),
        sleep(50),
      ]);
    }
    throw new Error('timed out waiting for ' + tag + ' got ' + received.map((frame) => frame.tag).join(','));
  }
  return { socket, received, until };
}

async function protocolChecks() {
  if (!/^ID[0-9A-F]{8}-[0-9A-Za-z]{8}$/.test(loginId)) {
    throw new Error('w01-check requires a local qualified login id as argv[3]');
  }

  const guest = await openGameSocket();
  guest.socket.send(JSON.stringify({ tag: 'HELO', name: 'NoName', sx: 'M', extra: 'keep-me' }));
  const guestHelo = await guest.until('HELO');
  assert.equal(guestHelo.uname, 'NoName');
  assert.notEqual(guestHelo.uname, 'TENHOU-PLATFORM');
  assert.equal(guestHelo.PF4 != null, true);
  guest.socket.send('<Z/>');
  await guest.until('Z');
  guest.socket.send('<PXR V="9"/>');
  const ranking = await guest.until('RANKING');
  assert.equal(typeof ranking.v2, 'string');
  guest.socket.close();

  const registered = await openGameSocket();
  registered.socket.send(JSON.stringify({ tag: 'HELO', name: loginId, sx: 'M', gpid: 'w01-gpid-not-ownership' }));
  const hello = await registered.until('HELO');
  assert.equal(hello.uname, loginId);
  assert.equal(hello.auth, undefined);
  registered.socket.send('<PXR v="9"/>');
  await registered.until('RANKING');
  registered.socket.send('<Z/>');
  await registered.until('Z');
  registered.socket.close();

  const bye = await openGameSocket();
  bye.socket.send(JSON.stringify({ tag: 'HELO', name: 'NoName', sx: 'M' }));
  await bye.until('HELO');
  const closed = new Promise((resolve) => bye.socket.addEventListener('close', resolve));
  bye.socket.send('<BYE/>');
  const byeResult = await Promise.race([
    bye.until('ERR').then((frame) => ({ kind: 'ERR', frame })),
    closed.then(() => ({ kind: 'close' })),
    sleep(5000).then(() => ({ kind: 'timeout' })),
  ]);
  assert.notEqual(byeResult.kind, 'timeout', 'raw BYE did not reach a handler');
  try { bye.socket.close(); } catch { /* already closed */ }

  const json = await openGameSocket();
  json.socket.send(JSON.stringify({ tag: 'HELO', name: loginId === hello.uname ? 'NoName' : 'NoName', sx: 'F' }));
  const female = await json.until('HELO');
  assert.equal(female.uname, 'NoName');
  json.socket.close();

  console.log('PASS W01 protocol passthrough', {
    guestHelo: guestHelo.uname,
    registeredHelo: hello.uname,
    ranking: ranking.v2,
    bye: byeResult.kind,
  });
}

async function viewportChecks() {
  const browser = await chromium.launch({ channel: 'chrome' });
  try {
    const page = await browser.newPage({ locale: 'zh-CN', viewport: { width: 1280, height: 720 } });
    const failures = [];
    const manifests = new Map();
    const downloads = new Set();
    const sockets = [];
    page.on('pageerror', (error) => failures.push(error.message));
    page.on('request', (request) => {
      if (/^https?:/.test(request.url()) && new URL(request.url()).origin !== origin) failures.push(request.url());
    });
    page.on('response', (response) => {
      if (!response.ok() && !response.url().endsWith('/4/lan.js')) failures.push(response.status() + ' ' + response.url());
    });
    page.on('requestfinished', (request) => {
      if (request.url().endsWith('.dat')) downloads.add(new URL(request.url()).pathname);
    });
    page.on('websocket', (ws) => {
      sockets.push(ws.url());
      if (!ws.url().includes('/ws')) return;
      ws.on('framereceived', ({ payload }) => {
        const frame = parseFrame(payload);
        if (frame.tag === 'FILE') manifests.set(frame.name, Buffer.from(frame.content, 'base64').toString());
      });
    });
    await page.goto(origin + '/4/');
    const html = await page.content();
    assert.equal(html.includes('lan.js'), false, 'served HTML still injects lan.js');
    assert.equal(await page.locator('#lan-room').count(), 0);
    for (const [width, height, size] of [[1280, 720, '01920x01440'], [3840, 2160, '02640x01980'], [844, 390, '01920x01440']]) {
      await page.setViewportSize({ width, height });
      const names = ['0/_res0_01440x01080', '2/_obj1_' + size, '3/_sdw0_' + size, '9/_obj0_' + size];
      const deadline = Date.now() + 15000;
      while (Date.now() < deadline) {
        if (names.every((name) => manifests.has(name + '.ini') && downloads.has('/4/res/' + name + '.dat'))) break;
        await page.waitForTimeout(100);
      }
      assert.ok(
        names.every((name) => manifests.has(name + '.ini') && downloads.has('/4/res/' + name + '.dat')),
        'resource load failed at ' + width + 'x' + height + ' ' + JSON.stringify([Array.from(manifests.keys()), Array.from(downloads), failures]),
      );
      await page.getByText('游客登录', { exact: true }).waitFor({ timeout: 8000 });
      console.log('viewport', width, height, Array.from(manifests.keys()), failures);
      manifests.clear();
      downloads.clear();
    }
    assert.deepEqual(failures, []);
    assert.ok(sockets.some((url) => url.endsWith('/ws')), 'resource /ws missing');
    assert.equal(sockets.some((url) => url.includes('mjv.jp') || url.includes('tenhou.net')), false);
    console.log('PASS W01 three viewports', sockets);
  } finally {
    await browser.close();
  }
}

async function loginHeartbeatCheck() {
  if (!loginId) return;
  const browser = await chromium.launch({ channel: 'chrome' });
  try {
    const context = await browser.newContext({ locale: 'zh-CN', viewport: { width: 960, height: 720 } });
    const page = await context.newPage();
    const failures = [];
    const sent = [];
    const received = [];
    page.on('pageerror', (error) => failures.push(error.message));
    page.on('request', (request) => {
      if (/^https?:/.test(request.url()) && new URL(request.url()).origin !== origin) failures.push(request.url());
    });
    page.on('websocket', (socket) => {
      if (!socket.url().endsWith('/4/game')) return;
      socket.on('framesent', ({ payload }) => sent.push(parseFrame(payload)));
      socket.on('framereceived', ({ payload }) => received.push(parseFrame(payload)));
    });
    await page.goto(origin + '/4/');
    await page.evaluate((id) => localStorage.setItem('uname', id), loginId);
    await page.reload();
    await page.locator('button[name=c6]').waitFor({ timeout: 15000 });
    await page.locator('button[name=c6]').click();
    const deadline = Date.now() + 15000;
    while (Date.now() < deadline && !received.some((frame) => frame.tag === 'HELO')) await page.waitForTimeout(100);
    const hello = sent.find((frame) => frame.tag === 'HELO');
    assert.equal(hello && hello.name, loginId);
    assert.equal(await page.locator('#lan-room').count(), 0);
    await page.waitForTimeout(12000);
    assert.deepEqual(failures, [], 'page errors after heartbeat window: ' + failures.join(' | '));
    assert.ok(sent.some((frame) => frame.tag === 'Z' && String(frame.raw || '').startsWith('<')), 'raw Z heartbeat missing');
    assert.ok(received.some((frame) => frame.tag === 'Z'), 'server Z echo missing');
    const body = await page.innerText('body');
    assert.equal(body.includes('局域网好友桌'), false);
    console.log('PASS W01 login heartbeat window', {
      sent: sent.map((frame) => frame.tag),
      received: received.map((frame) => frame.tag),
      pxr: sent.filter((frame) => frame.tag === 'PXR').map((frame) => frame.raw),
    });
    await context.close();
  } finally {
    await browser.close();
  }
}

(async () => {
  await protocolChecks();
  await viewportChecks();
  await loginHeartbeatCheck();
})().catch((error) => {
  console.error(error && error.stack ? error.stack : error);
  process.exitCode = 1;
});
