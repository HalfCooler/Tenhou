'use strict';

const assert = require('node:assert/strict');

function parseMatchArgs(argv, { allowRoom = false, entry = 'legacy-friend-room' } = {}) {
  const flags = argv.filter((arg) => arg.startsWith('--'));
  const positional = argv.filter((arg) => !arg.startsWith('--'));
  const unknown = flags.filter((flag) => !['--calls', '--realtime', '--reconnect-first'].includes(flag));
  if (!allowRoom && unknown.length) {
    throw new Error('unknown flags: ' + unknown.join(' '));
  }
  if (!allowRoom && positional.length > 3) {
    throw new Error(
      entry +
        ' does not accept a room number or extra positional arguments; got ' +
        positional.slice(3).join(' '),
    );
  }
  const [base = 'http://127.0.0.1:5085', size = '3', length = 'east'] = positional;
  const count = Number(size);
  assert.ok([3, 4].includes(count) && ['east', 'south'].includes(length), 'size must be 3 or 4 and length east or south');
  return {
    base,
    count,
    length,
    calls: flags.includes('--calls'),
    reconnectFirst: flags.includes('--reconnect-first'),
    speed: flags.includes('--realtime') ? 1 : 12,
    realtime: flags.includes('--realtime'),
    entry,
  };
}

function originJoinType(count, length) {
  // 1141 JOIN.t uses lobby,type. L0000 sanma east sample is 81; bit 16 = sanma, bit 8 = south.
  let type = 1;
  if (count === 3) type |= 16;
  if (length === 'south') type |= 8;
  type |= 64;
  return type;
}

module.exports = { parseMatchArgs, originJoinType };
