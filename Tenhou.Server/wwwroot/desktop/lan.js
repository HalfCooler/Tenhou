// Adapter for the 1141 game socket only. The original resource socket stays on /ws.
(() => {
  'use strict';
  const commands = {
    discard: 'DiscardTile',
    riichi: 'DeclareRiichi',
    tsumo: 'ClaimTsumo',
    ron: 'ClaimRon',
    nuki: 'ExtractNorth',
    skip: 'PassCall',
    draw: 'AbortForNineTerminals',
    pon: 'CallPon',
    chi: 'CallChi',
    open_kan: 'DeclareOpenKan',
    closed_kan: 'DeclareConcealedKan',
    added_kan: 'DeclareAddedKan',
  };
  const calls = [
    'skip',
    'pon',
    'open_kan',
    'chi',
    'closed_kan',
    'added_kan',
    'ron',
    'tsumo',
    null,
    'draw',
    'nuki',
  ];

  class DesktopLan extends EventTarget {
    constructor() {
      super();
      this.ws = new WebSocket((location.protocol === 'https:' ? 'wss://' : 'ws://') + location.host + '/4/game');
      this.ws.onopen = () => this.dispatchEvent(new Event('open'));
      this.ws.onmessage = (e) => {
        const { type, data } = JSON.parse(e.data);
        this.receive(type, data);
      };
      this.ws.onclose = () => {
        clearInterval(this.poll);
        if (!this.closed && this.match && !this.ended) {
          sessionStorage.lanResume = '1';
          // During a hotspot dropout navigating immediately would replace the page with a network error.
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
        if (this.room && !this.match) this.post('ReadRoom');
      }, 2000);
    }
    get readyState() {
      return this.ws.readyState;
    }
    post(type, data = {}) {
      if (this.paused && data.window_id) {
        // The platform freezes its action clock until all seats are back.
        this.pending = { type, data };
        return;
      }
      if (this.readyState === 1) this.ws.send(JSON.stringify({ version: 2, type, data }));
    }
    emit(frame) {
      this.dispatchEvent(new MessageEvent('message', { data: JSON.stringify(frame) }));
    }
    close() {
      this.closed = true;
      this.panel?.remove();
      this.menu?.remove();
      if (this.ended) delete sessionStorage.lanResume;
      if (this.ended) this.post('AcknowledgeMatchResult', { match_id: this.match });
      this.ws.close();
    }
    send(text) {
      if (text.startsWith('<')) {
        this.post('Heartbeat');
        return;
      }
      const f = JSON.parse(text);
      switch (f.tag) {
        case 'HELO':
          this.post(
            sessionStorage.lanToken ? 'ResumeSession' : 'LoginAsGuest',
            sessionStorage.lanToken ? { resume_token: sessionStorage.lanToken } : {},
          );
          break;
        case 'GOK':
          if (!this.resuming) this.post('AcknowledgeMatchAssignment', { match_id: this.match });
          break;
        case 'NEXTREADY':
          if (this.resuming && this.stage === 'play') break;
          this.post(this.intro ? 'AcknowledgeMatchIntro' : 'RequestNextRound', { match_id: this.match });
          this.intro = false;
          break;
        case 'JOIN':
          if (f.t) {
            const flags = Number(f.t.split(',')[1]);
            this.practice(flags & 16 ? 3 : 4, flags & 8 ? 'south' : 'east');
          }
          break;
        case 'REACH':
          if (this.window?.actions.some((a) => a.kind === 'riichi')) {
            this.reach = true;
            this.emit({ tag: 'REACH', who: 0, step: 1 });
          }
          break;
        case 'D':
          this.act(this.reach ? 'riichi' : 'discard', f);
          break;
        case 'N':
          this.act(calls[f.type || 0], f);
          break;
        case 'ECHO':
          this.emit({ tag: 'ECHO' });
          break;
      }
    }
    act(kind, f) {
      const w = this.window;
      if (!w) return;
      const action = w.actions.find(
        (a) =>
          a.kind === kind &&
          (f.p == null || a.tile_ids.includes(+f.p)) &&
          (f.hai == null || a.tile_ids.includes(+f.hai)) &&
          (f.hai0 == null || (a.tile_ids.includes(+f.hai0) && a.tile_ids.includes(+f.hai1))),
      );
      // The client cannot undo a locally animated discard. Recover the server view.
      if (!action) {
        location.reload();
        return;
      }
      const data = { match_id: this.match, window_id: w.window_id },
        tiles = action.tile_ids;
      if (['discard', 'riichi', 'added_kan', 'nuki'].includes(kind)) data.tile_id = tiles[0];
      if (kind === 'pon' || kind === 'chi') data.hand_tile_ids = tiles;
      if (kind === 'closed_kan') data.tile_ids = tiles;
      this.window = null;
      if (kind === 'discard' || kind === 'riichi') this.localDiscard = data.tile_id;
      this.post(commands[kind], data);
    }
    practice(n, length) {
      if (this.room) return;
      this.post('StartPractice', { queue_id: String((n === 3 ? 103 : 101) + (length === 'south' ? 1 : 0)) });
    }
    assign(a) {
      this.assigned = a;
      this.match = a.match_id;
      this.panel?.remove();
      sessionStorage.lanResume = '1';
      const rule = Array(45).fill(0);
      const base = a.local_time_ms === 8000 ? 3 : a.local_time_ms >= 60000 ? a.local_time_ms / 1000 : 5;
      for (const i of [36, 39, 42]) {
        rule[i] = base;
        rule[i + 1] = a.local_time_ms / 1000 - base;
      }
      if (a.exit_allowed) {
        const menu = (this.menu = document.createElement('button'));
        menu.textContent = '解散';
        menu.id = 'lan-exit';
        menu.style.cssText =
          'position:fixed;left:0;top:0;z-index:99998;font:13px system-ui;padding:6px;color:white;background:#0009;border:1px solid #888;pointer-events:auto';
        menu.onclick = () => {
          if (confirm('确定申请结束这场对局？')) this.post('RequestMatchExit', { table: this.match });
        };
        document.body.append(menu);
      }
      this.emit({ tag: 'GO', type: a.display_flags, lobby: this.room?.room || 0, csrule: rule.join(',') });
    }
    players(list) {
      const order = [0, 1, 2, 3].map((i) => list[(i + this.assigned.viewer_seat) % 4]);
      const frame = {
        tag: 'UN',
        dan: order.map((p) => p.rank).join(','),
        rate: order.map((p) => p.rating).join(','),
        sx: order.map((p) => p.gender).join(','),
      };
      order.forEach((p, i) => (frame['n' + i] = p.present ? encodeURIComponent(p.name) : ''));
      this.emit(frame);
    }
    restore(d) {
      if (this.match) {
        location.reload();
        return;
      }
      this.stage = d.stage;
      this.resuming = d.stage !== 'gok';
      this.assign(d.assigned);
      if (!this.resuming) return;
      this.players(d.players);
      this.intro = d.stage === 'intro';
      this.emit({
        tag: this.intro ? 'TAIKYOKU' : 'SAIKAI',
        oya: d.frames.length ? +d.frames[0].oya : (4 - this.assigned.viewer_seat) % 4,
      });
      if (!d.frames.length) return;
      // Fold the finished turns, then replay the last draw and pending calls through Nb.
      this.emit(DesktopLan.fold(d.frames.slice(0, d.cut)));
      this.window = d.window;
      const tail = d.frames.slice(d.cut);
      for (const [i, frame] of tail.entries()) {
        if (i !== tail.length - 1 || !d.window) delete frame.t;
        if (frame.owari) this.ended = true;
        if (frame.tag !== 'PROF') DesktopLan.replay(frame);
      }
    }
    receive(type, d) {
      switch (type) {
        case 'SessionResumeRejected':
          if (d.reason !== 'SessionInUse') {
            delete sessionStorage.lanToken;
            delete sessionStorage.lanResume;
          }
          setTimeout(() => location.reload(), 1000);
          break;
        case 'SessionEstablished':
          sessionStorage.lanToken = d.resume_token;
          this.cursor = +d.request_cursor;
          this.seated = d.seated === '1';
          this.emit({
            tag: 'HELO',
            uname: encodeURIComponent(sessionStorage.lanName || 'NoName'),
            expire: '0',
            expiredays: '0',
          });
          if (!this.seated && d.panel === 'ranked') this.post('SwitchLobbyPanel', { panel: 'practice' });
          break;
        case 'PracticeLobbySnapshot':
          if (!this.seated && !this.ended) this.lobby();
          break;
        case 'FriendRoomSnapshot':
          this.room = d;
          if (this.ui) {
            this.ui.querySelector('#setup').hidden = true;
            this.ui.querySelector('#room').hidden = false;
            this.ui.querySelector('#number').textContent = d.room;
            this.ui.querySelector('#status').textContent =
              (d.match_type === 'standard3' ? '三麻' : '四麻') +
              ' · ' +
              (d.length === 'east' ? '东风' : '半庄') +
              '　入座 ' +
              d.members +
              '　准备 ' +
              d.ready;
            this.ui.querySelector('#ready').textContent = d.queued === '1' ? '取消准备' : '准备';
            this.ui.querySelector('#leave').disabled = d.queued === '1';
          }
          break;
        case 'RoomRequestRejected':
        case 'QueueJoinRejected':
        case 'RequestError':
          alert(d.text || d.code);
          break;
        case 'DesktopRestore':
          this.restore(d);
          break;
        case 'MatchPaused':
          this.paused = d.paused;
          if (!this.paused && this.pending) {
            const { type, data } = this.pending;
            this.pending = null;
            this.post(type, data);
          }
          if (this.menu) this.menu.textContent = d.paused ? '等待重连 · 解散' : '解散';
          break;
        case 'MatchExited':
          delete sessionStorage.lanResume;
          location.reload();
          break;
        case 'ExitVote':
          if (d.show === '1' && d.choice === '-1') {
            const yes = confirm('是否同意解散本桌？');
            this.post('ExitVote', { table: this.match, id: d.id, yes: yes ? '1' : '0' });
          }
          break;
        case 'MatchAssigned':
          this.assign(d);
          break;
        case 'MatchPlayers':
          this.players(d.players);
          break;
        case 'MatchIntroStarted':
          this.intro = true;
          this.emit({ tag: 'TAIKYOKU', oya: (d.dealer - this.assigned.viewer_seat + 4) % 4 });
          break;
        case 'ActionWindowOpened':
          if (this.match === d.match_id) this.window = d;
          break;
        case 'DesktopEvent':
          if (d.tag === 'REACH' && +d.who === 0 && +d.step === 1 && this.reach) {
            this.reach = false;
            return;
          }
          if (d.tag === 'INIT') {
            this.stage = 'play';
            this.reach = false;
            this.window = null;
          }
          if (d.tag === 'AGARI' || d.tag === 'RYUUKYOKU') this.stage = 'next';
          if (/^[Dd]\d/.test(d.tag)) {
            if (this.localDiscard === Number(d.tag.slice(1))) this.localDiscard = null;
            else DesktopLan.replay(d);
            return;
          }
          if (d.tag === 'PROF') return;
          if (d.owari) this.ended = true;
          this.emit(d);
          break;
      }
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
        this.post('SetGuestName', { name: sessionStorage.lanName || 'NoName' });
        return true;
      };
      const request = (type, data = {}) => this.post(type, { ...data, rid: String(++this.cursor) });
      $('practice').onclick = () => {
        if (!identify()) return;
        this.practice(+$('count').value, $('length').value);
      };
      $('create').onclick = () => {
        if (!identify()) return;
        request('CreateFriendRoom', {
          rule: 'riichi',
          match_type: 'standard' + $('count').value,
          length: $('length').value,
          full_table: '1',
        });
      };
      ui.querySelector('form').onsubmit = (e) => {
        e.preventDefault();
        if (!identify()) return;
        request('JoinFriendRoom', { room: $('code').value });
      };
      $('leave').onclick = () => request('LeaveFriendRoom');
      $('ready').onclick = () => {
        if (this.room.queued === '1') this.post('CancelQueue');
        else this.post('JoinFriendRoomQueue', { room_number: this.room.room, revision: this.room.revision });
        this.post('ReadRoom');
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
