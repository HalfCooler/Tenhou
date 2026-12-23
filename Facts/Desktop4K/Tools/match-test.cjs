const { chromium } = require('./.tools/node_modules/playwright-core');
const assert = require('node:assert/strict');
const [base = 'http://127.0.0.1:5085', size = '3', length = 'east'] = process.argv.slice(2);
const count = Number(size),
  calls = process.argv.includes('--calls'),
  speed = process.argv.includes('--realtime') ? 1 : 12;
assert.ok([3, 4].includes(count) && ['east', 'south'].includes(length));
const path = (label) => __dirname + '/.tools/desktop-' + count + '-' + length + '-' + label + '.png';
(async () => {
  const b = await chromium.launch({
    channel: 'chrome',
    args: [
      '--disable-background-timer-throttling',
      '--disable-renderer-backgrounding',
      '--disable-backgrounding-occluded-windows',
    ],
  });
  try {
    const pages = [],
      stats = {},
      errors = [],
      results = [],
      seats = [],
      rooms = [];
    let last = Date.now(),
      restored = 0,
      rounds = 0;
    for (let i = 0; i < count; i++) {
      const p = await b.newPage({
        locale: 'zh-CN',
        viewport: i === 1 ? { width: 844, height: 390 } : { width: 960, height: 720 },
      });
      pages.push(p);
      p.setDefaultTimeout(15000);
      p.on('pageerror', (e) => {
        console.log('ERR', i, e.stack);
        errors.push(e.message);
      });
      p.on('dialog', async (d) => {
        errors.push(d.message());
        await d.dismiss();
      });
      p.on('request', (r) => {
        if (new URL(r.url()).origin !== base) errors.push(r.url());
      });
      p.on('response', (r) => {
        if (!r.ok()) errors.push(r.url());
      });
      p.on('websocket', (s) => {
        if (!s.url().endsWith('/4/game')) return;
        s.on('framesent', ({ payload }) => {
          const { type } = JSON.parse(payload);
          stats[type] = (stats[type] || 0) + 1;
          if (!['ReadRoom', 'Heartbeat'].includes(type)) last = Date.now();
        });
        s.on('framereceived', ({ payload }) => {
          const { type, data: d } = JSON.parse(payload);
          if (type === 'MatchAssigned') {
            seats[i] = d.viewer_seat;
            if (d.player_count !== count || d.length !== length) errors.push('wrong match');
          }
          if (type === 'FriendRoomSnapshot') rooms[i] = d.room;
          if (type === 'RequestError' || type === 'QueueJoinRejected' || type === 'RoomRequestRejected')
            errors.push(type);
          if (type === 'DesktopRestore') restored++;
          const frames = type === 'DesktopEvent' ? [d] : type === 'DesktopRestore' ? d.frames : [];
          for (const f of frames) {
            if (
              /^([UVW]\d)/.test(f.tag) ||
              ['hai0', 'hai1', 'hai2', 'hai3'].some((k) => f.tag === 'INIT' && k in f)
            )
              errors.push('private tile leaked');
            if (f.tag === 'INIT') {
              if (count === 3 && f.hai.split(',').some((t) => t >= 4 && t < 32)) errors.push('invalid sanma tile');
              if (type === 'DesktopEvent' && i === 0) console.log('Round', ++rounds, f.seed);
            }
            if (f.owari) {
              const values = f.owari.split(',').map(Number);
              results[i] = Array.from({ length: count }, (_, seat) => {
                const index = ((seat - seats[i] + 4) % 4) * 2;
                return [values[index] * 100, values[index + 1]];
              });
            }
          }
        });
      });
      // Test-only access to 1141's own selectable slots and discard handler.
      // No injected game messages or substitute renderer.
      await p.route('**/4/latest.js', async (r) => {
        const res = await r.fetch();
        const code = (await res.text()).replace(
          'Nb.REINIT=Nb.INIT;',
          `Nb.REINIT=Nb.INIT;
      window.probe1141=()=>({hand:V[116][0].slice(0,14).map(h=>[h.v,h.flags])});
      window.pick1141=i=>R.c4(i);`,
        );
        await r.fulfill({ response: res, body: code });
      });
      await p.addInitScript(
        ({ speed, calls }) => {
          const raf = window.requestAnimationFrame.bind(window);
          window.requestAnimationFrame = (cb) => raf((t) => cb(t * speed));
          window.addEventListener('load', () => {
            const { receive } = DesktopLan.prototype;
            DesktopLan.prototype.receive = function (t, d) {
              window.lan = this;
              return receive.call(this, t, d);
            };
            setInterval(() => {
              const g = window.lan;
              if (!g?.match || !window.probe1141) return;
              const click = (name) => {
                const el = document.querySelector('button[name=' + name + ']:enabled');
                if (el && el.offsetWidth) {
                  el.click();
                  return true;
                }
              };
              if (click('c6')) return;
              if (document.querySelector('button[name=c8]:enabled')?.offsetWidth) return;
              if (!g.window) return;
              const actions = g.window.actions;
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
              const idx = view.hand.findIndex(
                ([id, flags]) =>
                  flags & 16 &&
                  !(flags & 64) &&
                  actions.some((a) => a.kind === (g.reach ? 'riichi' : 'discard') && a.tile_ids.includes(id)),
              );
              if (idx >= 0) {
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
                  .filter(
                    (x) =>
                      x.flags & 16 &&
                      !(x.flags & 64) &&
                      actions.some(
                        (a) => a.kind === (g.reach ? 'riichi' : 'discard') && a.tile_ids.includes(x.id),
                      ),
                  );
                choices.sort((a, b) => rank(a.id) - rank(b.id));
                pick1141(choices[0].i);
              }
            }, 60);
          });
        },
        { speed, calls },
      );
      await p.goto(base + '/4/');
      await p.getByText('游客登录', { exact: true }).click();
      await p.fill('#name', '玩家' + i);
      {
        if (!i) {
          await p.selectOption('#count', String(count));
          await p.selectOption('#length', length);
          await p.click('#create');
          await p.waitForSelector('#number:visible');
        } else {
          await p.fill('#code', await pages[0].innerText('#number'));
          await p.click('#join');
        }
        await p.click('#ready');
      }
    }
    let shot = false;
    for (let j = 0; j < (speed === 1 ? 7200 : 1000); j++) {
      await pages[0].waitForTimeout(500);
      if (!shot && stats.DiscardTile >= 10) {
        shot = true;
        await Promise.all(pages.map((p, i) => p.screenshot({ path: path('seat' + i) })));
        await pages[1].reload();
      }
      if (stats.AcknowledgeMatchResult === count || errors.length || Date.now() - last > 45000) break;
    }
    console.log(stats, { rounds, restored, results: JSON.stringify(results) });
    assert.deepEqual(errors, []);
    assert.ok(shot && restored > 0 && rounds > 1);
    assert.equal(new Set(seats).size, count);
    assert.equal(stats.AcknowledgeMatchResult, count);
    for (let i = 0; i < count; i++) {
      assert.deepEqual(results[i], results[0]);
      await pages[i].waitForSelector('button[name=c8]:visible');
      const popup = await pages[i].innerText('body');
      assert.ok(popup.includes('終局') || popup.includes('终局'), popup);
      for (let j = 0; j < count; j++) assert.ok(popup.includes('玩家' + j), popup);
      for (const [score] of results[i]) assert.ok(popup.includes(String(score)), popup);
    }
    assert.equal(
      results[0].reduce((s, [v]) => s + v, 0),
      count === 3 ? 105000 : 100000,
    );
    await pages[0].waitForTimeout(1600);
    await pages[0].screenshot({ path: path('result') });
    await Promise.all(pages.map((p) => p.click('button[name=c8]:visible')));
    for (const [i, p] of pages.entries()) {
      await p.waitForSelector('#number:visible');
      assert.equal(await p.innerText('#number'), rooms[i]);
    }
    assert.deepEqual(errors, []);
    console.log('PASS Desktop 4K 1141', count, length);
  } finally {
    await b.close();
  }
})().catch((e) => {
  console.error(e);
  process.exitCode = 1;
});
