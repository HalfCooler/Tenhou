'use strict';

const { parseFrame, isPrivateLeak } = require('./driver-frame.cjs');

function screenshotPath(count, length, label) {
  return __dirname + '/.tools/desktop-' + count + '-' + length + '-' + label + '.png';
}

async function createPlayer(browser, index, options) {
  const { base, count, length, speed, calls, installDriverHooks } = options;
  const context = await browser.newContext({
    locale: 'zh-CN',
    viewport: index === 1 ? { width: 844, height: 390 } : { width: 960, height: 720 },
  });
  const page = await context.newPage();
  page.setDefaultTimeout(15000);

  const player = {
    index,
    context,
    page,
    errors: [],
    sent: [],
    received: [],
    stats: {},
    seats: undefined,
    absent: [],
    room: undefined,
    result: undefined,
    rounds: 0,
    restored: 0,
    lastActivity: Date.now(),
    sawGo: false,
    sawBye: false,
    ended: false,
  };

  page.on('pageerror', (error) => {
    console.log('ERR', index, error.stack);
    player.errors.push(error.message);
  });
  page.on('dialog', async (dialog) => {
    player.errors.push(dialog.message());
    await dialog.dismiss();
  });
  page.on('request', (request) => {
    if (new URL(request.url()).origin !== base) player.errors.push(request.url());
  });
  page.on('response', (response) => {
    if (!response.ok()) player.errors.push(response.url());
  });
  page.on('websocket', (socket) => {
    if (!socket.url().endsWith('/4/game')) return;
    socket.on('framesent', ({ payload }) => {
      let frame;
      try {
        frame = parseFrame(payload);
      } catch (error) {
        player.errors.push('unparsed sent frame: ' + error.message);
        return;
      }
      player.sent.push(frame);
      const tag = frame.tag;
      player.stats[tag] = (player.stats[tag] || 0) + 1;
      if (!['ROOMREAD', 'Z'].includes(tag)) player.lastActivity = Date.now();
    });
    socket.on('framereceived', ({ payload }) => {
      let frame;
      try {
        frame = parseFrame(payload);
      } catch (error) {
        player.errors.push('unparsed received frame: ' + error.message);
        return;
      }
      player.received.push(frame);
      if (frame.tag === 'GO') {
        player.sawGo = true;
        const flags = Number(frame.type);
        if (((flags & 16) !== 0) !== (count === 3) || ((flags & 8) !== 0) !== (length === 'south')) {
          player.errors.push('wrong match');
        }
      }
      if (frame.tag === 'UN') {
        player.seats = decodeURIComponent(frame.n0 || '');
        player.absent = [0, 1, 2, 3].filter((seat) => !decodeURIComponent(frame['n' + seat] || ''));
      }
      if (frame.tag === 'ROOM') player.room = frame.room;
      if (frame.tag === 'ERR' || frame.tag === 'QUEUEREJECT' || frame.tag === 'REJECT') {
        player.errors.push(frame.tag + (frame.text || frame.code || frame.reason ? ':' + (frame.text || frame.code || frame.reason) : ''));
      }
      if (frame.tag === 'REINIT') player.restored++;
      if (isPrivateLeak(frame)) player.errors.push('private tile leaked');
      if (frame.tag === 'INIT') {
        if (count === 3 && String(frame.hai || '').split(',').some((tile) => tile >= 4 && tile < 32)) {
          player.errors.push('invalid sanma tile');
        }
        if (index === 0) console.log('Round', ++player.rounds, frame.seed);
      }
      if (frame.owari) {
        player.ended = true;
        const values = String(frame.owari).split(',').map(Number);
        player.result = [0, 1, 2, 3]
          .filter((seat) => !(player.absent || []).includes(seat))
          .map((seat) => [values[seat * 2] * 100, values[seat * 2 + 1]]);
      }
      if (frame.tag === 'BYE' && frame.who == null) player.sawBye = true;
    });
  });

  if (installDriverHooks) {
    await installMatchDriverHooks(page, { speed, calls });
  }

  return player;
}

async function installMatchDriverHooks(page, { speed, calls }) {
  // Test-only access to 1141's own selectable slots and discard handler.
  // No injected game messages or substitute renderer.
  await page.route('**/4/latest.js', async (route) => {
    const response = await route.fetch();
    const code = (await response.text()).replace(
      'Nb.REINIT=Nb.INIT;',
      `Nb.REINIT=Nb.INIT;
      window.probe1141=()=>({hand:V[116][0].slice(0,14).map(h=>[h.v,h.flags])});
      window.pick1141=i=>R.c4(i);`,
    );
    await route.fulfill({ response, body: code });
  });
  await page.addInitScript(
    ({ speed, calls }) => {
      const raf = window.requestAnimationFrame.bind(window);
      window.requestAnimationFrame = (cb) => raf((t) => cb(t * speed));
      const NativeWebSocket = window.WebSocket;
      window.WebSocket = new Proxy(NativeWebSocket, {
        construct(target, args) {
          const socket = Reflect.construct(target, args);
          if (String(args[0] || '').includes('/4/game')) {
            socket.addEventListener('message', (event) => {
              try {
                const frame = JSON.parse(event.data);
                if (frame && frame.tag === 'GO') window.__originMatch = true;
                if (frame && frame.tag === 'BYE') window.__originMatch = false;
              } catch {
                /* origin XML is outbound only */
              }
            });
          }
          return socket;
        },
      });
      window.addEventListener('load', () => {
        setInterval(() => {
          if (!window.__originMatch || !window.probe1141) return;
          const click = (name) => {
            const el = document.querySelector('button[name=' + name + ']:enabled');
            if (el && el.offsetWidth) {
              el.click();
              return true;
            }
          };
          if (click('c6')) return;
          if (document.querySelector('button[name=c8]:enabled')?.offsetWidth) {
            window.__originMatch = false;
            return;
          }
          if (
            click('c22-0') ||
            click('c22-1') ||
            click('c22-5') ||
            click('c22-2') ||
            (calls && [10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21].some((n) => click('c22-' + n))) ||
            click('c22-4')
          )
            return;
          const view = probe1141();
          const rank = (id) =>
            view.hand.reduce(
              (a, [t]) =>
                a +
                (t >= 136 || id === t
                  ? 0
                  : id >> 2 === t >> 2
                    ? 4
                    : id < 108 && Math.floor(id / 36) === Math.floor(t / 36)
                      ? Math.max(0, 3 - Math.abs((id >> 2) - (t >> 2)))
                      : 0),
              0,
            );
          const choices = view.hand
            .map(([id, flags], i) => ({ id, i, flags }))
            .filter((x) => x.flags & 16 && !(x.flags & 64));
          choices.sort((a, b) => rank(a.id) - rank(b.id));
          if (choices[0]) pick1141(choices[0].i);
        }, 60);
      });
    },
    { speed, calls },
  );
}

async function openDesktop(player, base) {
  await player.page.goto(base + '/4/');
}

function collectErrors(players) {
  return players.flatMap((player) => player.errors.map((message) => 'p' + player.index + ':' + message));
}

function mergeStats(players) {
  const stats = {};
  for (const player of players) {
    for (const [tag, count] of Object.entries(player.stats)) stats[tag] = (stats[tag] || 0) + count;
  }
  return stats;
}

module.exports = {
  createPlayer,
  openDesktop,
  collectErrors,
  mergeStats,
  screenshotPath,
};
