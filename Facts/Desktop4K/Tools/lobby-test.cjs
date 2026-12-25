'use strict';

// New lobby driver. CLI:
//   node lobby-test.cjs [base] [size] [length] [--calls] [--realtime] [--reconnect-first]
// Room numbers and ready clicks are not parameters. Missing origin L0000 entry fails;
// this script never falls back to friend-room create/join/ready.

const { parseMatchArgs } = require('./driver-args.cjs');
const { launchBrowser } = require('./driver-browser.cjs');
const { createPlayer, openDesktop } = require('./driver-player.cjs');
const { reserveOriginLobbies } = require('./driver-login.cjs');
const { playUntilFinished } = require('./driver-play.cjs');
const { verifyOriginMatch } = require('./driver-check.cjs');
const { releaseAll } = require('./driver-release.cjs');

let options;
try {
  options = parseMatchArgs(process.argv.slice(2), { allowRoom: false, entry: 'origin-lobby' });
} catch (error) {
  console.error(error.message || error);
  process.exit(1);
}

const loginIds = String(process.env.W01_LOGIN_IDS || '')
  .split(',')
  .map((id) => id.trim())
  .filter(Boolean);

(async () => {
  const browser = await launchBrowser();
  const players = [];
  try {
    for (let i = 0; i < options.count; i++) {
      const player = await createPlayer(browser, i, { ...options, installDriverHooks: true });
      players.push(player);
      await openDesktop(player, options.base);
    }
    await reserveOriginLobbies(players, { ...options, loginIds });
    const play = await playUntilFinished(players, { ...options, restoreReload: false });
    await verifyOriginMatch(players, play, { ...options, loginIds });
    console.log('PASS Desktop 4K origin lobby', options.count, options.length);
  } finally {
    await releaseAll(browser, players);
  }
})().catch((error) => {
  console.error(error && error.stack ? error.stack : error);
  process.exitCode = 1;
});
