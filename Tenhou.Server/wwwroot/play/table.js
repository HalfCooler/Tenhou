'use strict';
const $=s=>document.querySelector(s), board=$('#board'), lobby=$('#lobby');
let ws,online=false,rid=0,room,match,snapshot,deadline=0,locked=false,waiting=false;
const send=(type,data={})=>{if(ws.readyState===1)ws.send(JSON.stringify({version:2,type,data}))};
const status=t=>$('#status').textContent=t;
function notify(t){$('#notice').textContent=t;setTimeout(()=>$('#notice').textContent='',4000)}
let submitted=0,vote=null;
function connect(){
  submitted=0;
  ws=new WebSocket((location.protocol==='https:'?'wss://':'ws://')+location.host+'/play/ws');
  ws.onopen=()=>sessionStorage.resume?send('ResumeSession',{resume_token:sessionStorage.resume}):send('LoginAsGuest');
  ws.onclose=()=>{online=false;status('断线 · 正在重连');board.inert=lobby.inert=true;setTimeout(connect,1100)};
  ws.onmessage=e=>{const {type,data}=JSON.parse(e.data);receive(type,data)};
}
function receive(type,d){
  switch(type){
    case 'SessionResumeRejected':if(d.reason!=='SessionInUse')delete sessionStorage.resume;ws.close();return;
    case 'SessionEstablished':
      online=true;board.inert=lobby.inert=false;sessionStorage.resume=d.resume_token;rid=+d.request_cursor;status('已连接');
      if(d.seated==='0'&&d.panel==='ranked')send('SwitchLobbyPanel',{panel:'practice'});return;
    case 'PracticeLobbySnapshot':
      match=null;snapshot=null;waiting=false;board.hidden=true;lobby.hidden=false;room=null;
      $('#room').hidden=true;$('#setup').hidden=false;status('局域网 · 已连接');return;
    case 'FriendRoomSnapshot':
      room=d;$('#setup').hidden=true;$('#room').hidden=false;$('#number').textContent=d.room;
      $('#members').textContent=(d.match_type==='standard3'?'三麻':'四麻')+' · '+(d.length==='east'?'东风':'半庄')+'　入座 '+d.members+'　准备 '+d.ready;
      $('#ready').textContent=d.queued==='1'?'取消准备':'准备';$('#leave').disabled=d.queued==='1';return;
    case 'QueueJoined':send('ReadRoom');return;
    case 'RoomRequestRejected':case 'QueueJoinRejected':case 'RequestError':notify(d.text||d.code);return;
    case 'MatchPaused':
      if(snapshot&&d.match_id===match){snapshot.paused=d.paused;deadline=0;render()}return;
    case 'ExitVote':vote=d.show==='1'?d:null;if(snapshot)render();return;
    case 'MatchExited':vote=null;return;
    case 'MatchAssigned':enter(d.match_id);send('AcknowledgeMatchAssignment',{match_id:match});return;
    case 'MatchIntroStarted':send('AcknowledgeMatchIntro',{match_id:match});return;
    case 'MatchSnapshot':
      enter(d.match_id);
      if(d.stage==='gok'||d.stage==='intro'){send(d.stage==='gok'?'AcknowledgeMatchAssignment':'AcknowledgeMatchIntro',{match_id:match});return}
      if(!d.round)return;
      if(!d.round.ended)waiting=false;
      snapshot=d;locked=d.action_window?.window_id===submitted;deadline=d.clock?Date.now()+d.clock.total_ms:0;render();return;
    case 'ActionClockChanged':deadline=Date.now()+d.total_ms;return;
    case 'ReadinessAccepted':case 'MatchPlayers':return;
  }
}
function enter(id){
  if(match!==id){submitted=0;board.innerHTML='正在入座…';match=id}
  lobby.hidden=true;board.hidden=false;
}
setInterval(()=>{if(online)send(room&&!match?'ReadRoom':'Heartbeat')},2000);
setInterval(()=>{if($('#timer'))$('#timer').textContent=deadline?Math.max(0,Math.ceil((deadline-Date.now())/1000))+' 秒':''},200);
$('#nickname').value=sessionStorage.nickname||'';
function identify(){
  const name=$('#nickname').value.trim();
  if(name&&!/^[\p{L}\p{N}_-]{1,10}$/u.test(name)){notify('昵称请使用汉字、字母、数字、短横线或下划线');return false}
  sessionStorage.nickname=name;
  send('SetGuestName',{name:name||'NoName'});
  return true;
}
function request(type,data={}){
  if(type==='LeaveFriendRoom'||identify())send(type,{...data,rid:String(++rid)});
}
$('#create').onclick=()=>request('CreateFriendRoom',{rule:'riichi',match_type:'standard'+$('#count').value,length:$('#length').value,full_table:'1'});
$('form').onsubmit=e=>{e.preventDefault();request('JoinFriendRoom',{room:$('form input').value})};
$('#ready').onclick=()=>{if(room.queued==='1')send('CancelQueue');else send('JoinFriendRoomQueue',{room_number:room.room,revision:room.revision});send('ReadRoom')};
$('#leave').onclick=()=>request('LeaveFriendRoom');
$('#practice').onclick=()=>identify()&&send('StartPractice',{queue_id:String(101+($('#count').value==='3'?2:0)+($('#length').value==='south'?1:0))});
const commands={discard:'DiscardTile',riichi:'DeclareRiichi',tsumo:'ClaimTsumo',ron:'ClaimRon',nuki:'ExtractNorth',skip:'PassCall',draw:'AbortForNineTerminals',pon:'CallPon',chi:'CallChi',open_kan:'DeclareOpenKan',closed_kan:'DeclareConcealedKan',added_kan:'DeclareAddedKan'};
const labels={riichi:'立直',tsumo:'自摸',ron:'荣和',nuki:'拔北',skip:'过',draw:'九种九牌',pon:'碰',chi:'吃',open_kan:'明杠',closed_kan:'暗杠',added_kan:'加杠'};
function act(a){
  if(locked||snapshot.paused||!online)return;
  locked=true;submitted=snapshot.action_window.window_id;
  const data={match_id:match,window_id:snapshot.action_window.window_id},t=a.tile_ids;
  if(['discard','riichi','added_kan','nuki'].includes(a.kind))data.tile_id=t[0];
  if(['pon','chi'].includes(a.kind))data.hand_tile_ids=t;
  if(a.kind==='closed_kan')data.tile_ids=t;
  send(commands[a.kind],data);
  render();
}
function tile(id,cls='',action){
  const n=id>>2,s=Math.floor(n/9),v=n%9+1,red=snapshot.assigned.red_tiles.includes(id);
  const name=s===3?'東南西北白發中'[n-27]:v+'萬筒索'[s];
  const el=document.createElement(action?'button':'span');
  el.className='tile '+cls+(red||n===33?' red':s===2||n===32?' green':'');
  el.title=(red?'赤':'')+name;el.dataset.tile=id;el.setAttribute('aria-label',el.title);
  if(s===3)el.textContent=name;
  else if(s===0){node(el,'number','一二三四五六七八九'[v-1]);node(el,'wan','萬')}
  else{
    const face=node(el,'face '+(s===1?'dots':'bamboo')+' v'+v);
    const layout=['','5','28','159','1379','13579','134679','1234679','12346789','123456789'][v];
    for(const k of layout){
      const pip=node(face,'pip');
      pip.style.gridArea=(Math.floor((k-1)/3)+1)+' / '+((k-1)%3+1);
    }
    node(el,'index',String(v));
  }
  if(action){el.dataset.kind=action.kind;el.onclick=()=>act(action)}
  return el;
}
function node(parent,cls,text=''){
  const e=document.createElement('div');e.className=cls;e.textContent=text;parent.append(e);return e;
}
function button(parent,text,fn,kind){
  const b=document.createElement('button');b.textContent=text;b.dataset.kind=kind;b.onclick=fn;parent.append(b);return b;
}
const yakuNames='门清自摸 立直 一发 抢杠 岭上开花 海底摸月 河底捞鱼 平和 断幺九 一杯口 自风东 自风南 自风西 自风北 场风东 场风南 场风西 场风北 白 发 中 双立直 七对子 混全带幺九 一气通贯 三色同顺 三色同刻 三杠子 对对和 三暗刻 小三元 混老头 二杯口 纯全带幺九 混一色 清一色 人和 天和 地和 大三元 四暗刻 四暗刻单骑 字一色 绿一色 清老头 九莲宝灯 纯正九莲宝灯 国士无双 国士十三面 大四喜 小四喜 四杠子 宝牌 里宝牌 赤宝牌'.split(' ');
yakuNames[114]='拔北宝牌';
const drawNames={'':'荒牌流局',nm:'流局满贯',yao9:'九种九牌',ron3:'三家和',reach4:'全员立直',kan4:'四杠散了',kaze4:'四风连打'};
function render(){
  const d=snapshot,r=d.round,a=d.assigned,me=a.viewer_seat,n=a.player_count;
  const wind=i=>'东南西北'[(i-r.dealer+n)%n];
  const seats=r.seats.slice(0,n),self=seats[me],actions=d.paused||locked?[]:d.action_window?.actions||[];
  board.replaceChildren();
  status((n===3?'三麻':'四麻')+' / '+(a.length==='south'?'半庄':'东风')+'　你是'+wind(me)+'家');
  const field=node(board,'field players'+n);
  const center=node(field,'center','东南西北'[r.round_index>>2]+(r.round_index%4+1)+'局　'+r.honba+' 本场');
  node(center,'meta','余 '+((n===3?51:70)-r.normal_draws-r.replacements)+' 枚　立直棒 '+r.riichi_sticks);
  const dora=node(center,'dora','宝牌指示　');
  for(const id of r.dora_indicators)dora.append(tile(id));
  for(const p of seats){
    const i=p.seat,pos=(i-me+n)%n;
    const pane=node(field,'seat '+(['self','right',n===3?'left':'across','left'][pos]));
    node(pane,'player'+(i===r.turn?' active':''),wind(i)+'　'+(i===me?'我':d.players[i].name)+'　'+p.score+(p.riichi_state?'　立直':''));
    const melds=node(pane,'melds');
    for(const m of p.melds){
      const group=node(melds,'group');
      for(const id of m.tile_ids)group.append(tile(id,id===m.called_tile_id?'called':''));
    }
    if(p.nuki_tile_ids.length)melds.append(' 北 × '+p.nuki_tile_ids.length);
    const river=node(pane,'river');
    for(const t of p.discards)river.append(tile(t.tile_id,(t.claimed?'claimed ':'')+(t.riichi?'reach ':'')));
    if(i===r.last_discard_seat&&river.lastChild)river.lastChild.classList.add('last');
  }
  const bar=node(board,'actions',d.paused?'对局暂停，等待重连':actions.length?'请选择操作':'等待其他玩家');
  node(bar,'time').id='timer';
  if(r.ended)bar.hidden=true;
  for(const opt of actions.filter(o=>o.kind!=='discard')){
    const b=button(bar,labels[opt.kind],()=>act(opt),opt.kind);
    if(['chi','pon','riichi','added_kan','closed_kan'].includes(opt.kind))for(const id of opt.tile_ids)b.append(tile(id));
  }
  if(vote){
    node(bar,'','解散投票 · '+vote.yes+' 票同意 / '+vote.total+' 人');
    if(vote.choice==='-1')for(const yes of ['1','0'])button(bar,yes==='1'?'同意':'继续',()=>send('ExitVote',{table:match,id:vote.id,yes}),'vote');
  }else if(a.exit_allowed&&!r.ended)button(bar,'解散',()=>{if(confirm('发起解散对局？'))send('RequestMatchExit',{table:match})},'exit');
  const hand=node(board,'hand');
  const order=self.hand_tile_ids.filter(t=>t!==self.drawn_tile_id);
  if(self.drawn_tile_id>=0)order.push(self.drawn_tile_id);
  for(const id of order)hand.append(tile(id,id===self.drawn_tile_id?'drawn':'',actions.find(o=>o.kind==='discard'&&o.tile_ids[0]===id)));
  if(r.ended||r.complete){
    const box=node(board,'result');
    function deltas(event){
      node(box,'delta',event.score_delta.slice(0,n).map((v,i)=>wind(i)+' '+(v>0?'+':'')+v).join('　'));
    }
    for(const w of r.winning_settlements){
      const han=w.yaku.reduce((sum,y)=>sum+y.han,0);
      node(box,'win',wind(w.winner_seat)+'家'+(w.winner_seat===w.from_seat?'自摸':'荣和 · '+wind(w.from_seat)+'家放铳')+'　'+(w.yakuman.length?'役满':w.fu+' 符 '+han+' 翻')+'　'+w.hand_points+' 点');
      const cards=node(box,'cards');
      for(const id of [...w.hand_tile_ids,...w.melds.flatMap(m=>m.tile_ids)])cards.append(tile(id,id===w.winning_tile_id?'last':''));
      node(box,'yaku',[...w.yaku.map(y=>(yakuNames[y.id]||y.id)+' ×'+y.han),...w.yakuman.map(id=>yakuNames[id]||id)].join('　'));
      deltas(w);
    }
    if(r.draw_settlement){
      const draw=r.draw_settlement;
      node(box,'win',drawNames[draw.reason]||'流局');
      for(const p of draw.revealed_hands){
        const cards=node(box,'cards',wind(p.seat)+'家　');
        for(const id of p.tile_ids)cards.append(tile(id));
      }
      deltas(draw);
    }
    if(r.final_standings){
      node(box,'win','终局');
      r.final_standings.slice(0,n).sort((x,y)=>y.score-x.score||x.seat-y.seat).forEach((p,i)=>node(box,'rank',(i+1)+' 位　'+wind(p.seat)+'家 '+(p.seat===me?'我':d.players[p.seat].name)+'　'+p.score+'　'+p.match_points+' pt'));
      button(box,'返回大厅',()=>send('AcknowledgeMatchResult',{match_id:match}),'back').className='gold';
    }else if(!waiting)button(box,'下一局',()=>{waiting=true;send('RequestNextRound',{match_id:match});render()},'next').className='gold';
    else node(box,'','等待其他玩家准备');
  }
}
connect();
