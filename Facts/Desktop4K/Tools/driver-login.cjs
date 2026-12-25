'use strict';

const { originJoinType } = require('./driver-args.cjs');

async function loginGuest(player) {
  await player.page.getByText('游客登录', { exact: true }).click();
}

async function loginLocalId(player, loginId, { count, length } = {}) {
  if (!loginId) throw new Error('local qualified login id is required');
  const type = count ? originJoinType(count, length) : null;
  await player.page.evaluate(({ id, count, type }) => {
    localStorage.setItem('uname', id);
    if (type != null) {
      const parts = (localStorage.getItem('rule') || '1,9,1,81,65').split(',');
      while (parts.length < 5) parts.push('');
      if (count === 3) parts[3] = String(type);
      else parts[4] = String(type);
      localStorage.setItem('rule', parts.join(','));
    }
  }, { id: loginId, count, type });
  await player.page.reload();
  const ok = player.page.locator('button[name=c6]');
  await ok.waitFor({ state: 'visible', timeout: 15000 });
  await ok.click();
}

async function friendRoomOverlayVisible(page) {
  return page.locator('#lan-room').isVisible().catch(() => false);
}

async function enterFriendRooms(players, { count, length }) {
  for (const [index, player] of players.entries()) {
    await loginGuest(player);
    await player.page.fill('#name', '玩家' + index);
    if (index === 0) {
      await player.page.selectOption('#count', String(count));
      await player.page.selectOption('#length', length);
      await player.page.click('#create');
      await player.page.waitForSelector('#number:visible');
    } else {
      await player.page.fill('#code', await players[0].page.innerText('#number'));
      await player.page.click('#join');
    }
    await player.page.click('#ready');
  }
}

function missingRealEntry(reason, details) {
  const error = new Error('real L0000 reservation entry missing: ' + reason + (details ? ' | ' + details : ''));
  error.code = 'MISSING_REAL_ENTRY';
  return error;
}

function observedBridgeSignals(player) {
  const tags = new Set([...player.sent, ...player.received].map((frame) => frame.tag));
  const signals = [];
  if (tags.has('SESSION') || tags.has('CAPS') || tags.has('RESUME')) signals.push('platform handshake SESSION/CAPS');
  if ([...tags].some((tag) => String(tag).startsWith('ROOM'))) signals.push('friend-room ROOM* frames');
  if (tags.has('SWITCHPANEL')) signals.push('SWITCHPANEL practice');
  const joins = player.sent.filter((frame) => frame.tag === 'JOIN' && frame.t);
  for (const join of joins) {
    const type = Number(String(join.t).split(',')[1]);
    if ([101, 102, 103, 104].includes(type)) signals.push('JOIN rewritten to practice queue ' + join.t);
  }
  return signals;
}

async function openRankedTab(page, count) {
  const tab = page.locator(count === 3 ? 'input[name=tg0].tab1' : 'input[name=tg0].tab2');
  if (await tab.count()) {
    await tab.first().evaluate((el) => {
      el.checked = true;
      el.dispatchEvent(new Event('change', { bubbles: true }));
    });
  }
}

async function reserveOriginLobbies(players, { count, length, loginIds }, returning = false, onJoined) {
  const type = originJoinType(count, length);
  if (!Array.isArray(loginIds) || loginIds.length < players.length) {
    throw missingRealEntry(
      'local qualified login ids are required for L0000 reservation',
      'guest login cannot reserve ranked tables',
    );
  }
  for (const [index, player] of players.entries()) {
    if (!returning) await loginLocalId(player, loginIds[index], { count, length });
    const helloDeadline = Date.now() + 15000;
    while (Date.now() < helloDeadline && !player.received.some((frame) => frame.tag === 'HELO')) {
      if (player.errors.length) throw new Error(player.errors.join(' | '));
      await player.page.waitForTimeout(100);
    }
    const helloOut = player.sent.find((frame) => frame.tag === 'HELO');
    if (!helloOut || helloOut.name !== loginIds[index]) {
      throw missingRealEntry(
        '1141 HELO did not keep the local login id',
        'player ' + player.index,
      );
    }
    const helloIn = player.received.find((frame) => frame.tag === 'HELO');
    if (!helloIn || helloIn.uname === 'TENHOU-PLATFORM') {
      throw missingRealEntry(
        'origin HELO missing after local id login',
        'player ' + player.index,
      );
    }

    const overlay = await friendRoomOverlayVisible(player.page);
    const signals = observedBridgeSignals(player);
    if (overlay) signals.unshift('friend-room overlay #lan-room/#create/#ready');
    if (signals.length) {
      throw missingRealEntry(
        'Desktop Web currently exposes the friend-room bridge instead of origin L0000 JOIN',
        'player ' + player.index + ': ' + signals.join('; '),
      );
    }

    await openRankedTab(player.page, count);
    const join = player.page.locator(count === 3 ? '#join3' : '#join4');
    const joinVisible = await join.isVisible().catch(() => false);
    const joinDisabled = joinVisible ? await join.isDisabled().catch(() => true) : true;
    if (!joinVisible || joinDisabled) {
      throw missingRealEntry(
        'origin lobby JOIN control is unavailable',
        'player ' + player.index + ' selector ' + (count === 3 ? '#join3' : '#join4'),
      );
    }
    await join.click();
    const joinDeadline = Date.now() + 5000;
    while (Date.now() < joinDeadline && !player.sent.some((frame) => frame.tag === 'JOIN')) {
      await player.page.waitForTimeout(100);
    }
    const sentJoin = player.sent.find((frame) => frame.tag === 'JOIN');
    if (!sentJoin || sentJoin.t !== '0,' + type) {
      throw missingRealEntry(
        'origin JOIN.t was not sent',
        'player ' + player.index + ' ' + JSON.stringify(sentJoin || null),
      );
    }
    if (onJoined) await onJoined(player);
  }

  const deadline = Date.now() + 20000;
  while (Date.now() < deadline) {
    const errors = players.flatMap((player) => player.errors);
    if (errors.length) throw new Error(errors.join(' | '));
    for (const player of players) {
      const signals = observedBridgeSignals(player);
      if (signals.length) {
        throw missingRealEntry(
          'origin JOIN did not stay on the L0000 reservation path',
          'player ' + player.index + ': ' + signals.join('; '),
        );
      }
      const rejected = player.received.find(
        (frame) =>
          frame.tag === 'RESERVATIONS' && frame.code ||
          frame.tag === 'ERR' ||
          frame.tag === 'REJECT' ||
          frame.tag === 'QUEUEREJECT',
      );
      if (rejected) {
        throw missingRealEntry(
          'L0000 reservation was rejected',
          'player ' + player.index + ' ' + rejected.tag + ' ' + (rejected.code || rejected.text || rejected.reason || ''),
        );
      }
    }
    if (players.every((player) => player.sawGo)) {
      for (const player of players) {
        const go = player.received.find((frame) => frame.tag === 'GO');
        if (!go || Number(go.type) !== type || String(go.lobby) !== '0') {
          throw missingRealEntry('GO arrived without L0000 lobby', 'player ' + player.index);
        }
        if ([101, 102, 103, 104].includes(Number(go.type))) {
          throw missingRealEntry('GO used a practice queue type', 'player ' + player.index + ' type=' + go.type);
        }
      }
      return;
    }
    await players[0].page.waitForTimeout(250);
  }
  throw missingRealEntry(
    'timed out waiting for origin L0000 GO after JOIN t=0,' + type,
    'no friend-room fallback was attempted',
  );
}

module.exports = {
  loginGuest,
  loginLocalId,
  enterFriendRooms,
  reserveOriginLobbies,
  friendRoomOverlayVisible,
  missingRealEntry,
};
