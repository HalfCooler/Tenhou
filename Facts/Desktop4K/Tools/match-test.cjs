const {chromium}=require('./.tools/node_modules/playwright-core');
const assert=require('node:assert/strict');
const [base='http://127.0.0.1:5085',count='3',length='east']=process.argv.slice(2);
(async()=>{
 const browser=await chromium.launch({channel:'chrome',args:['--disable-background-timer-throttling','--disable-renderer-backgrounding']});
 try{
 const pages=[],results=[],errors=[],seats=new Set(),rounds=new Set(),stats={};
 let reloaded=false;
 for(let i=0;i<+count;i++){
   const viewport=[{width:1280,height:800},{width:844,height:390},{width:390,height:844},{width:1366,height:768}][i];
   const p=await browser.newPage({viewport});pages.push(p);
   p.setDefaultTimeout(7000);
   p.on('request',r=>{if(new URL(r.url()).origin!==base)errors.push('external request')});
   p.on('pageerror',e=>{console.error(e);errors.push(e.message)});
   p.on('websocket',s=>s.on('framereceived',({payload})=>{
     const {type,data:d}=JSON.parse(payload);
     if(type==='RequestError'||type.endsWith('Rejected')){console.log(type,d);errors.push(type)}

     if(type!=='MatchSnapshot'||!d.round)return;
     const r=d.round,me=d.assigned.viewer_seat;
     if(d.players[me].name!=='玩家'+(i+1))errors.push('nickname');
     seats.add(me);rounds.add(r.round_index);
     if(d.assigned.player_count!==+count||d.assigned.length!==length)errors.push('assignment');
     for(const player of r.seats){
       if(player.seat!==me&&(player.hand_tile_ids.length||player.deal_hand_tile_ids.length||player.drawn_tile_id!==-1))errors.push('privacy');
       if(count==='3'&&player.hand_tile_ids.some(t=>t>=4&&t<32))errors.push('invalid manzu');
     }
     if(count==='3'&&d.action_window?.actions.some(a=>a.kind==='chi'))errors.push('sanma chi');
     if(r.seats.slice(0,+count).reduce((sum,p)=>sum+p.score,0)+1000*r.riichi_sticks!==(count==='3'?105000:100000))errors.push('points');
     if(r.final_standings)results[i]=r.final_standings.slice(0,+count);
   }));
   p.on('websocket',s=>s.on('framesent',({payload})=>{
     const {type}=JSON.parse(payload);stats[type]=(stats[type]||0)+1;
   }));
   await p.addInitScript(calls=>{
     new MutationObserver(()=>{
       const el=document.querySelector('[data-kind=tsumo],[data-kind=ron]')||document.querySelector('[data-kind=nuki]')||
         document.querySelector('[data-kind=riichi]')||
         (calls&&document.querySelector('[data-kind=closed_kan],[data-kind=open_kan],[data-kind=added_kan],[data-kind=pon],[data-kind=chi]'))||document.querySelector('[data-kind=skip]')||
         document.querySelector('[data-kind=discard]')||document.querySelector('[data-kind=next]');
       if(el&&!el.dataset.clicked&&!document.querySelector('#board').inert){el.dataset.clicked='1';setTimeout(()=>{if(el.isConnected)el.click()},30)}
     }).observe(document,{childList:true,subtree:true});
   },process.argv.includes('--calls'));
   await p.goto(base+'/play/');
   await p.fill('#nickname','玩家'+(i+1));
   if(!i){
     await p.selectOption('#count',count);await p.selectOption('#length',length);
     await p.click('#create');await p.waitForSelector('#number:visible');
   }else{
     await p.fill('form input',await pages[0].innerText('#number'));await p.click('#join');
   }
   await p.click('#ready');
 }
 try{
   await pages[0].waitForSelector('.hand .tile');
   await pages[0].waitForFunction(()=>document.querySelectorAll('.river .tile').length>=12||document.querySelector('.rank'));
   await Promise.all(pages.map((p,i)=>p.screenshot({path:__dirname+'/.tools/hand'+count+'-'+i+'.png'})));
   for(const p of pages)assert.ok(await p.evaluate(()=>document.documentElement.scrollWidth<=innerWidth+1),'horizontal overflow');
   await pages[1].reload();reloaded=true;
   await Promise.all(pages.map(p=>p.waitForSelector('[data-kind=back]',{timeout:240000})));
   await pages[0].screenshot({path:__dirname+'/.tools/end'+count+'.png'});
   assert.equal(seats.size,+count);assert.equal(results.length,+count);
   assert.ok(rounds.size>=+count*(length==='south'?2:1)||results[0].some(s=>s.score<0));assert.equal(stats.ResumeSession,1);
   assert.equal(results[0].length,+count);
   for(const p of pages)assert.equal(await p.locator(".rank").count(),+count);
   for(let i=0;i<+count;i++)assert.deepEqual(results[i],results[0]);
   assert.equal(results[0].reduce((s,x)=>s+x.score,0),count==='3'?105000:100000);
   assert.deepEqual(errors,[]);
   await Promise.all(pages.map(p=>p.click('[data-kind=back]')));
   await Promise.all(pages.map(p=>p.waitForSelector('#room:visible')));
   console.log('PASS',count,length,results[0]);
 }finally{
   if(results.length!==+count)for(const p of pages)console.log((await p.innerText('body')).slice(-200));
   console.log({stats,reloaded,rounds:[...rounds]});
 }
 } finally {await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
