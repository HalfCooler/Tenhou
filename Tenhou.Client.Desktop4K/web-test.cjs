const { chromium } = require('./.tools/node_modules/playwright-core');
const assert = require('node:assert/strict');
const origin = process.argv[2] || 'http://127.0.0.1:5084';
(async () => {
  const browser = await chromium.launch({channel:'chrome'});
  try {
    const page = await browser.newPage({locale:'zh-CN', viewport:{width:1280,height:720}});
    const failures = [], manifests = new Map(), downloads = new Set();
    page.on('pageerror', e => failures.push(e.message));
    page.on('request', r => {
      if (/^https?:/.test(r.url()) && new URL(r.url()).origin !== origin) failures.push(r.url());
    });
    page.on('response', r => {
      if (!r.ok()) failures.push(r.status()+' '+r.url());
    });
    page.on('requestfinished', r => {
      if (r.url().endsWith('.dat')) downloads.add(new URL(r.url()).pathname);
    });
    page.on('websocket', ws => {
      console.log(ws.url());
      ws.on('framereceived', ({payload}) => {
        const {tag,name,content} = JSON.parse(payload);
        if (tag === 'FILE') manifests.set(name,Buffer.from(content,'base64').toString());
      });
    });
    await page.goto(origin+'/4/');
    for (const [width,height,size] of [[1280,720,'01920x01440'],[3840,2160,'02640x01980'],[2560,1440,'01920x01440']]) {
      await page.setViewportSize({width,height});
      const names = ['0/_res0_01440x01080','2/_obj1_'+size,'3/_sdw0_'+size,'9/_obj0_'+size];
      await assertEventually(() => names.every(n => manifests.has(n+'.ini') && downloads.has('/4/res/'+n+'.dat')));
      await page.getByText('游客登录',{exact:true}).waitFor({timeout:5000});
      await page.waitForTimeout(600);
      console.log(width,height,Array.from(manifests.keys()),failures);
      await page.screenshot({path:__dirname+'/.tools/web-'+width+'.png'});
      assert.deepEqual(failures,[]);
      manifests.clear();
      downloads.clear();
    }
    async function assertEventually(test) {
      for(let i=0;i<100;i++){
        if(test()) return;
        await page.waitForTimeout(100);
      }
      throw Error(JSON.stringify([Array.from(manifests),Array.from(downloads),failures]));
    }
  } finally { await browser.close(); }
})();
