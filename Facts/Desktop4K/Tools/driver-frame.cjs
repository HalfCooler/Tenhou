'use strict';

function parseFrame(payload) {
  const text = String(payload ?? '');
  if (!text) return { tag: '', raw: text };
  if (text[0] === '{') {
    const frame = JSON.parse(text);
    return frame && typeof frame === 'object' ? frame : { tag: '', raw: text };
  }
  if (text[0] === '<') {
    const match = text.match(/^<\s*([A-Za-z0-9_]+)/);
    const frame = { tag: match ? match[1] : '', raw: text };
    for (const attr of text.matchAll(/([A-Za-z0-9_]+)="([^"]*)"/g)) frame[attr[1]] = attr[2];
    return frame;
  }
  return { tag: '', raw: text };
}

function isPrivateLeak(frame) {
  if (/^([UVW]\d)/.test(frame.tag || '')) return true;
  return frame.tag === 'INIT' && ['hai0', 'hai1', 'hai2', 'hai3'].some((key) => key in frame);
}

module.exports = { parseFrame, isPrivateLeak };
