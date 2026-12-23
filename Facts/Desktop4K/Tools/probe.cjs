const fs=require('node:fs'),z=require('node:zlib'),{chromium}=require('./.tools/node_modules/playwright-core');
process.chdir(__dirname);
(async()=>{
 const browser=await chromium.launch({channel:'chrome'});
 try{
 const page=await browser.newPage();
 page.on('pageerror',e=>console.error(e.message));
 page.on('console',m=>console.log(m.text().slice(0,100)));
 await page.route('**/*',r=>{
  const name=new URL(r.request().url()).pathname.slice(1);
  if(!name)return r.fulfill({contentType:'text/html',body:'<body></body>'});
  if(/^([34])\/res\/img\/(bglogow_0921x0651|bg_lobby[012])\.png$/.test(name))
   return r.fulfill({path:'../Origin/'+name.split('/').pop()});
  if(!/^_(res2|(?:obj[01]|sdw0)_(1920x1440|2640x1980))\.dat$/.test(name)){console.log('blocked',name.slice(0,50));return r.abort()};
  let body=fs.readFileSync('../../../Tenhou.Client.Windows/assets/'+(name.startsWith('_sdw')?'shadows/':'packs/')+name);
  return r.fulfill({body:name==='_res2.dat'?z.gunzipSync(body):body});
 });
 for(const size of ['1920x1440','2640x1980']){
  await page.goto('https://offline.invalid/');
  await page.addScriptTag({path:'../Origin/inflate_min.js'});
  const js=fs.readFileSync('../Origin/1141.js','utf8');
  if(require('node:crypto').createHash('sha256').update(js).digest('hex')!=='a2997e3553a101ec4b6648f62cf2a56b5d5dcb8a6fa7656d341c886176daebe1')throw Error('Unexpected script version');
  await page.addScriptTag({content:js.slice(0,js.lastIndexOf('(function(){function f(){z(T.Bb.style'))+'window.test4={rc,sc,P};})();'});
  console.log(size,await page.evaluate(async size=>{
   const {rc,sc,P}=test4;
   const load=async name=>(await fetch('/_'+name+'.dat')).arrayBuffer();
   rc.kc(await load('res2'));
   const keys='td af ub cf bf xd wb Dc $e mf qd Vb Yb Zb ff jf vb Ma vd Xb sd ef hf lf ud Wb rd df gf kf wd'.split(' ');
   const missing=keys.filter(k=>!rc[P[k]]).map(k=>P[k]);
   const images=Object.keys(rc).filter(k=>/^\d+$/.test(k)&&rc.createImageData(k));
   console.log('missing',JSON.stringify(missing),'images',images.length);
   for(const type of ['obj1','sdw0','obj0'])sc.kc(await load(type+'_'+size));
   sc.Ej();
   const counts=[];
   for(const group of [sc.Tc,sc.rj]){
    const seen=new Set();
    for(const item of Object.values(group)){
     if(seen.has(item))continue;
     seen.add(item);
     const {xb,ec,dc,w,i}=item;
     const bytes=new Zlib.Inflate(new Uint8Array(xb,ec,dc)).decompress();
     const n=bytes.byteLength;
     if(group===sc.rj ? n!==((w+3)&~3)*i : n!==w*i*4 && n!==w*i+4*bytes[0]+1)
      throw Error('unexpected size '+[item.oa,n,w,i]);
    }
    counts.push(seen.size);
   }
   return counts;
  },size));
 }
 }finally{await browser.close()}
})();


