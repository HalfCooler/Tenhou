'use strict';

// Retired friend-room baseline. CLI remains:
//   node match-test.cjs [base] [size] [length] [--calls] [--realtime]
// W01 removed the Desktop friend-room overlay. This entry fails instead of
// recreating rooms or pretending the old path is origin L0000 acceptance.

const { parseMatchArgs } = require('./driver-args.cjs');

parseMatchArgs(process.argv.slice(2), { allowRoom: true, entry: 'legacy-friend-room' });
console.error(
  'friend-room Desktop path retired by W01; use lobby-test.cjs with local qualified login ids. This is not L0000 acceptance.',
);
process.exit(1);
