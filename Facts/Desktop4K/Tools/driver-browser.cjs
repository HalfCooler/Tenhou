'use strict';

const { chromium } = require('./.tools/node_modules/playwright-core');

async function launchBrowser() {
  return chromium.launch({
    channel: 'chrome',
    args: [
      '--disable-background-timer-throttling',
      '--disable-renderer-backgrounding',
      '--disable-backgrounding-occluded-windows',
    ],
  });
}

module.exports = { launchBrowser };
