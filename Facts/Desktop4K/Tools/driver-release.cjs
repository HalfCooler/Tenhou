'use strict';

async function releasePlayers(players) {
  for (const player of players) {
    try {
      await player.context.close();
    } catch {
      /* already closed */
    }
  }
}

async function releaseBrowser(browser) {
  if (!browser) return;
  try {
    await browser.close();
  } catch {
    /* already closed */
  }
}

async function releaseAll(browser, players) {
  await releasePlayers(players || []);
  await releaseBrowser(browser);
}

module.exports = { releasePlayers, releaseBrowser, releaseAll };
