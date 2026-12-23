const fs = require('node:fs');
const zlib = require('node:zlib');
const {chromium} = require('./.tools/node_modules/playwright-core');
process.chdir(__dirname);
const raw = process.argv.includes('--raw');
const packs = new Map();
const files = new Map([
  ['/4/', 'index.html'], ['/4/latest.js', '1141.js'],
  ['/ads/eventinfo.js', 'eventinfo.js'], ['/4/inflate_min.js', 'inflate_min.js']
]);

(async () => {
  const browser = await chromium.launch({channel:'chrome', headless:!process.argv.includes('--show')});
  try {
    const page = await browser.newPage({locale:'zh-CN', serviceWorkers:'block', viewport:{width:2560,height:1440}});
    page.on('pageerror', e => {console.error(e.message); process.exitCode = 1});
    await page.routeWebSocket('**/*', ws => ws.onMessage(message => {
      const match = /^<GET id="NoName" file="([0239]\/_(res0|obj1|sdw0|obj0)_\d+x\d+\.ini)"\/>$/.exec(message);
      if (!match) return console.log('Blocked non-resource message');
      const [,name,type] = match;
      console.log(name);
      if (raw) return;
      if (type !== 'res0' && !name.endsWith('_01920x01440.ini'))
        throw Error('Unsupported resolution: ' + name);
      const file = type === 'res0' ? 'packs/_res2.dat' :
        (type === 'sdw0' ? 'shadows' : 'packs') + '/_' + type + '_1920x1440.dat';
      const data = fs.readFileSync('../../../Tenhou.Client.Windows/assets/' + file);
      const body = type === 'res0' ? zlib.gunzipSync(data) : data;
      packs.set('/4/res/' + name.replace('.ini','.dat'), body);
      // Synthetic single-file manifest for the 1141 parser.
      const content = Buffer.from('local\nn=' + body.length + '\n').toString('base64');
      ws.send(JSON.stringify({tag:'FILE', name, content}));
    }));
    await page.route('**/*', r => {
      const p = new URL(r.request().url()).pathname;
      const headers = {'Access-Control-Allow-Origin':'*'};
      if (packs.has(p)) return r.fulfill({headers, body:packs.get(p)});
      const file = files.get(p) || (/^\/[34]\/res\/(lang|img|font)\/[\w/]+\.(json|ttf|jpg|png)$/.test(p) && p.split('/').pop());
      if (file && fs.existsSync('../Origin/'+file)) return r.fulfill({headers,path:'../Origin/'+file});
      console.log('Blocked',p);
      return r.abort();
    });
    await page.goto('https://tenhou.net/4/');
    if (raw) {
      await page.waitForTimeout(3000);
    } else {
      await page.getByText('OK',{exact:true}).click({timeout:10000});
      await page.getByText('\u6e38\u5ba2\u767b\u5f55',{exact:true}).waitFor({timeout:10000});
      await page.waitForTimeout(500);
    }
    console.log((await page.locator('body').innerText()).slice(0,300));
    await page.screenshot({path:raw ? '.tools/raw.png' : '.tools/start.png'});
    if (process.argv.includes('--show')) await page.waitForEvent('close',{timeout:0});
  } finally { await browser.close() }
})();

