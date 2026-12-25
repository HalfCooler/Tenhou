'use strict';

const { collectErrors, mergeStats, screenshotPath } = require('./driver-player.cjs');

async function playUntilFinished(players, options) {
  const { count, length, speed, restoreReload = false } = options;
  const pages = players.map((player) => player.page);
  let shot = false;
  const limit = speed === 1 ? 7200 : 1000;
  for (let step = 0; step < limit; step++) {
    await pages[0].waitForTimeout(500);
    const stats = mergeStats(players);
    const errors = collectErrors(players);
    const last = Math.max(...players.map((player) => player.lastActivity));
    if (!shot && (stats.D || 0) >= 10) {
      shot = true;
      await Promise.all(pages.map((page, index) => page.screenshot({ path: screenshotPath(count, length, 'seat' + index) })));
      if (restoreReload) await pages[1].reload();
    }
    if (players.every((player) => player.ended)) return { shot, stats, errors, timedOut: false };
    const bye = stats.BYE || 0;
    if (bye === players.length || errors.length || Date.now() - last > 45000) {
      return { shot, stats, errors, timedOut: Date.now() - last > 45000 && bye !== players.length };
    }
  }
  return {
    shot,
    stats: mergeStats(players),
    errors: collectErrors(players),
    timedOut: true,
  };
}

module.exports = { playUntilFinished };
