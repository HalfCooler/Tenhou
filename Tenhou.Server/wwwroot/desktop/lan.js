// LAN lobby and session bridge for the 1141 game socket. Match frames pass through unchanged.
(() => {
  'use strict';

  const xmlEscape = (value) =>
    String(value).replace(/&/g, '&amp;').replace(/"/g, '&quot;').replace(/</g, '&lt;');

  class DesktopLan extends EventTarget {
    constructor() {
      super();
      this.ws = new WebSocket((location.protocol === 'https:' ? 'wss://' : 'ws://') + location.host + '/4/game');
      this.ws.onopen = () => this.dispatchEvent(new Event('open'));
      this.ws.onmessage = (e) => this.receive(JSON.parse(e.data));
      this.ws.onclose = () => {
        clearInterval(this.poll);
        if (!this.closed && this.match && !this.ended) {
          sessionStorage.lanResume = '1';
          if (this.menu) this.menu.textContent = '正在重连…';
          const retry = async () => {
            if (this.closed) return;
            try {
              const response = await fetch('/4/lan.js', { cache: 'no-store', signal: AbortSignal.timeout(4000) });
              if (response.ok) {
                location.reload();
                return;
              }
            } catch { /* the host may still be offline */ }
            setTimeout(retry, 1500);
          };
          setTimeout(retry, 1000);
        } else if (!this.closed) this.dispatchEvent(new Event('close'));
      };
      this.poll = setInterval(() => {
        if (this.room && !this.match) this.post('ROOMREAD');
      }, 2000);
    }
    get readyState() {
      return this.ws.readyState;
    }
    post(tag, data = {}) {
      if (this.paused && (tag === 'D' || tag === 'N' || tag === 'REACH')) {
        this.pending = { tag, data };
        return;
      }
      if (this.readyState === 1) this.ws.send(JSON.stringify({ tag, ...data }));
    }
    emit(frame) {
      this.dispatchEvent(new MessageEvent('message', { data: JSON.stringify(frame) }));
    }
    close() {
      this.closed = true;
      this.panel?.remove();
      this.menu?.remove();
      if (this.ended) delete sessionStorage.lanResume;
      if (this.ended) this.post('BYE');
      this.ws.close();
    }
    send(text) {
      if (text.startsWith('<')) {
        this.post('Z');
        return;
      }
      const f = JSON.parse(text);
      if (f.tag === 'HELO') {
        if (sessionStorage.lanToken) this.post('RESUME', { token: sessionStorage.lanToken, presentation: '0' });
        else {
          this.post('HELO', { name: 'NoName', sx: 'M' });
        }
        return;
      }
      if (f.tag === 'JOIN' && f.t) {
        const flags = Number(String(f.t).split(',')[1]);
        this.practice(flags & 16 ? 3 : 4, flags & 8 ? 'south' : 'east');
        return;
      }
      const payload = Object.fromEntries(Object.entries(f).filter(([key]) => key !== 'tag'));
      this.post(f.tag, payload);
    }
    practice(n, length) {
      if (this.room) return;
      this.post('JOIN', { t: '0,' + String((n === 3 ? 103 : 101) + (length === 'south' ? 1 : 0)) });
    }
    receive(frame) {
      const tag = frame.tag;
      if (tag === 'RESUMEREJECTED') {
        if (frame.reason !== 'SessionInUse') {
          delete sessionStorage.lanToken;
          delete sessionStorage.lanResume;
        }
        setTimeout(() => location.reload(), 1000);
        return;
      }
      if (tag === 'SESSION') {
        sessionStorage.lanToken = frame.resume_token;
        this.cursor = +frame.rid;
        this.seated = frame.seated === '1';
        this.emit({
          tag: 'HELO',
          uname: encodeURIComponent(sessionStorage.lanName || 'NoName'),
          expire: '0',
          expiredays: '0',
        });
        if (!this.seated) this.post('SWITCHPANEL', { panel: 'practice' });
        return;
      }
      if (tag === 'HELO') {
        this.post('CAPS', { version: '1', sx: 'M', presentation: '0' });
        return;
      }
      if (tag === 'PANEL' || tag === 'CATALOGBEGIN' || tag === 'RULE' || tag === 'RULEFIELD' ||
          tag === 'RULECHOICE' || tag === 'QUEUEDEF' || tag === 'CATALOGEND' || tag === 'PROFILE' ||
          tag === 'CS' || tag === 'ACCEPT' || tag === 'READYACK' || tag === 'CLOCK' || tag === 'Z') {
        if (tag === 'CS' && !this.seated && !this.ended && !this.match) this.lobby();
        return;
      }
      if (tag === 'ROOM') {
        this.room = frame;
        if (this.ui) {
          this.ui.querySelector('#setup').hidden = true;
          this.ui.querySelector('#room').hidden = false;
          this.ui.querySelector('#number').textContent = frame.room;
          this.ui.querySelector('#status').textContent =
            (frame.match_type === 'standard3' ? '三麻' : '四麻') +
            ' · ' +
            (frame.length === 'east' ? '东风' : '半庄') +
            '　入座 ' +
            frame.members +
            '　准备 ' +
            frame.ready;
          this.ui.querySelector('#ready').textContent = frame.queued === '1' ? '取消准备' : '准备';
          this.ui.querySelector('#leave').disabled = frame.queued === '1';
        }
        return;
      }
      if (tag === 'REJECT' || tag === 'QUEUEREJECT' || tag === 'ERR') {
        alert(frame.text || frame.code);
        return;
      }
      if (tag === 'GO') {
        this.match = frame.table;
        this.panel?.remove();
        sessionStorage.lanResume = '1';
        if (frame.exit === '1') {
          const menu = (this.menu = document.createElement('button'));
          menu.textContent = '解散';
          menu.id = 'lan-exit';
          menu.style.cssText =
            'position:fixed;left:0;top:0;z-index:99998;font:13px system-ui;padding:6px;color:white;background:#0009;border:1px solid #888;pointer-events:auto';
          menu.onclick = () => {
            if (confirm('确定申请结束这场对局？')) this.post('EXIT', { table: this.match });
          };
          document.body.append(menu);
        }
        this.emit(frame);
        return;
      }
      if (tag === 'PAUSED') {
        this.paused = frame.show === '1';
        if (!this.paused && this.pending) {
          const pending = this.pending;
          this.pending = null;
          this.post(pending.tag, pending.data);
        }
        if (this.menu) this.menu.textContent = this.paused ? '等待重连 · 解散' : '解散';
        return;
      }
      if (tag === 'TABLEEND') {
        delete sessionStorage.lanResume;
        location.reload();
        return;
      }
      if (tag === 'EXITVOTE') {
        if (frame.show === '1' && frame.choice === '-1') {
          const yes = confirm('是否同意解散本桌？');
          this.post('EXITVOTE', { table: this.match, id: frame.id, yes: yes ? '1' : '0' });
        }
        return;
      }
      if (tag === 'AGARI' || tag === 'RYUUKYOKU') {
        if (frame.owari) this.ended = true;
      }
      if (tag === 'PROF') return;
      if (
        /^(GO|UN|TAIKYOKU|SAIKAI|INIT|REINIT|REACH|DORA|AGARI|RYUUKYOKU|N|BYE)$/.test(tag) ||
        /^[TUVWDEFGtuvwdefg]\d*$/.test(tag)
      )
        this.emit(frame);
    }
    lobby() {
      this.room = null;
      this.panel?.remove();
      const el = (this.panel = document.createElement('div'));
      el.id = 'lan-room';
      el.style.cssText =
        'position:fixed;inset:0;z-index:99999;display:grid;place-items:center;background:#0008;pointer-events:auto';
      const ui = (this.ui = el.attachShadow({ mode: 'open' }));
      ui.innerHTML = `<style>
      section{font:16px system-ui;color:#fff;background:linear-gradient(#284156,#0b1827);padding:20px;border:1px solid #ae9c6f;border-radius:6px;width:min(345px,82vw);max-height:82vh;overflow:auto}
      input,button,select{font:inherit;background:#101d2a;color:white;border:1px solid #6b8090;padding:9px;border-radius:4px;min-width:0}
      button{cursor:pointer;background:linear-gradient(#455968,#182939)}button:disabled{opacity:.5}
      .gold{background:linear-gradient(#a9742b,#583610);border-color:#dcaf68}
      div,form{display:flex;gap:8px;margin-top:12px}div>*,form>*{flex:1}strong{font-size:26px;color:#ffd989}small{color:#b4ccda}
    </style><section><b>局域网好友桌</b><article id="setup">
      <div><input id="name" placeholder="游客昵称（可选）" maxlength="10"></div>
      <div><select id="count"><option value="3">三人麻将</option><option value="4">四人麻将</option></select>
      <select id="length"><option value="east">东风战</option><option value="south">半庄战</option></select></div>
      <div><button id="create" class="gold">创建好友房</button><button id="practice">人机练习</button></div>
      <form><input required id="code" placeholder="四位房间号" pattern="[1-9][0-9]{3}" inputmode="numeric" maxlength="4"><button id="join">加入房间</button></form>
      </article><article id="room" hidden><p>房间号　<strong id="number"></strong></p><small id="status"></small>
      <div><button class="gold" id="ready">准备</button><button id="leave">离开房间</button></div></article></section>`;
      const $ = (id) => ui.querySelector('#' + id);
      $('name').value = sessionStorage.lanName || '';
      const identify = () => {
        const name = $('name').value.trim();
        if (name && !/^[\p{L}\p{N}_-]{1,10}$/u.test(name)) {
          alert('昵称请使用汉字、字母、数字、短横线或下划线');
          return false;
        }
        sessionStorage.lanName = name;
        this.post('SETNAME', { name: sessionStorage.lanName || 'NoName' });
        return true;
      };
      const request = (tag, data = {}) => this.post(tag, { ...data, rid: String(++this.cursor) });
      $('practice').onclick = () => {
        if (!identify()) return;
        this.practice(+$('count').value, $('length').value);
      };
      $('create').onclick = () => {
        if (!identify()) return;
        request('ROOMCREATE', {
          rule: 'riichi',
          match_type: 'standard' + $('count').value,
          length: $('length').value,
          full_table: '1',
        });
      };
      ui.querySelector('form').onsubmit = (e) => {
        e.preventDefault();
        if (!identify()) return;
        request('ROOMJOIN', { room: $('code').value });
      };
      $('leave').onclick = () => request('ROOMLEAVE');
      $('ready').onclick = () => {
        if (this.room.queued === '1') this.post('JOIN');
        else this.post('JOIN', { t: this.room.room + ',0', revision: this.room.revision });
        this.post('ROOMREAD');
      };
      document.body.append(el);
    }
  }
  window.DesktopLan = DesktopLan;
  if (sessionStorage.lanResume && sessionStorage.lanToken) {
    const retry = setInterval(() => {
      const guest = document.querySelector('button[name=guestok]:enabled');
      if (guest?.offsetWidth) {
        clearInterval(retry);
        guest.click();
      }
    }, 200);
    setTimeout(() => clearInterval(retry), 15000);
  }
})();
