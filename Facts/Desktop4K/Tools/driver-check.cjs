'use strict';

const assert = require('node:assert/strict');
const { screenshotPath } = require('./driver-player.cjs');

function assertNoPageErrors(players) {
  const errors = players.flatMap((player) => player.errors);
  assert.deepEqual(errors, []);
}

function assertFinishedTables(players) {
  for (const player of players) {
    assert.ok(player.sawGo, 'player ' + player.index + ' never received GO');
    assert.ok(player.ended, 'player ' + player.index + ' table did not finish');
    assert.ok(player.sawBye || (player.stats.BYE || 0) > 0, 'player ' + player.index + ' missing BYE');
  }
}

async function verifyFriendRoomMatch(players, play, { count, length }) {
  const results = players.map((player) => player.result);
  const seats = players.map((player) => player.seats);
  const rooms = players.map((player) => player.room);
  const rounds = players[0].rounds;
  const restored = players.reduce((sum, player) => sum + player.restored, 0);
  console.log(play.stats, { rounds, restored, results: JSON.stringify(results) });
  if (play.timedOut) throw new Error('match timed out before all tables finished');
  assert.deepEqual(play.errors, []);
  assert.ok(play.shot && restored > 0 && rounds > 1);
  assert.equal(new Set(seats).size, count);
  assert.equal(
    players.reduce((sum, player) => sum + (player.stats.BYE || 0), 0),
    count,
  );
  assertFinishedTables(players);
  for (let i = 0; i < count; i++) {
    assert.deepEqual(
      results[i].map(([score]) => score).sort((a, b) => a - b),
      results[0].map(([score]) => score).sort((a, b) => a - b),
    );
    await players[i].page.waitForSelector('button[name=c8]:visible');
    const popup = await players[i].page.innerText('body');
    assert.ok(popup.includes('終局') || popup.includes('终局'), popup);
    for (let j = 0; j < count; j++) assert.ok(popup.includes('玩家' + j), popup);
    for (const [score] of results[i]) assert.ok(popup.includes(String(score)), popup);
  }
  assert.equal(
    results[0].reduce((sum, [score]) => sum + score, 0),
    count === 3 ? 105000 : 100000,
  );
  await players[0].page.waitForTimeout(1600);
  await players[0].page.screenshot({ path: screenshotPath(count, length, 'result') });
  await Promise.all(players.map((player) => player.page.click('button[name=c8]:visible')));
  for (const [index, player] of players.entries()) {
    await player.page.waitForSelector('#number:visible');
    assert.equal(await player.page.innerText('#number'), rooms[index]);
  }
  assertNoPageErrors(players);
}

async function verifyOriginMatch(players, play, options) {
  const { count } = options;
  if (play.timedOut) throw new Error('match timed out before all tables finished');
  assert.deepEqual(play.errors, []);
  assert.equal(new Set(players.map((player) => player.seats)).size, count);
  for (const player of players) {
    assert.ok(player.sawGo && player.ended && player.result?.length === count, 'missing final result');
    await player.page.locator('button[name=c8]:visible').waitFor();
    player.sent = [];
    player.received = [];
    player.sawGo = false;
  }
  const expectLobby = async (player, reload) => {
    const page = player.page;
    if (reload) {
      await page.reload();
      await page.locator('button[name=c6]:visible').click();
    } else {
      page.on('framenavigated', (frame) => {
        if (frame === page.mainFrame()) player.errors.push('unexpected navigation on return');
      });
      await page.locator('button[name=c8]:visible').click();
    }
    await page.locator(count === 3 ? '#join3' : '#join4').waitFor({ state: 'visible' });
    assert.equal(await page.locator('#lan-room').count(), 0);
    for (const tag of ['HELO', 'LN']) assert.ok(player.received.some((m) => m.tag === tag), 'return missing ' + tag);
  };
  const confirmOthers = () => Promise.all(players.slice(1).map((p) => expectLobby(p, false)));
  await expectLobby(players[0], options.reconnectFirst);
  await require('./driver-login.cjs').reserveOriginLobbies(players, options, true, async (player) => {
    if (player.index === 0) await confirmOthers();
  });
  for (const player of players) {
    const deadline = Date.now() + 15000;
    while (!player.received.some((m) => m.tag === 'INIT')) {
      assertNoPageErrors(players);
      assert.ok(Date.now() < deadline, 'second table missing INIT for seat ' + player.index);
      await player.page.waitForTimeout(100);
    }
  }
  assertNoPageErrors(players);
  console.log('PASS', options.reconnectFirst ? 'first seat reconnected' : 'return without reload', 'second JOIN, GO and INIT');
}

module.exports = {
  verifyFriendRoomMatch,
  verifyOriginMatch,
  assertNoPageErrors,
  assertFinishedTables,
};
