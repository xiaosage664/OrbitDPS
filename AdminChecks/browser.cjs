const {chromium}=require('playwright-core'),cp=require('child_process'),assert=require('assert/strict'),path=require('path');
const out=path.resolve('out/v'+require('fs').readFileSync('VERSION','utf8').trim());
const server=cp.spawn(path.join(out,'Server/OrbitServer.exe'),['--admin-demo','--port','0','--stop-on-stdin'],{windowsHide:true});
server.stderr.pipe(process.stderr);
let timer=setTimeout(()=>{server.kill();process.exit(2)},50000);
server.stdout.once('data',async d=>{
 let browser;
 try{
 const url=String(d).match(/http:\/\/127\.0\.0\.1:\d+/)[0];
 const headers={'X-Orbit-Admin':'1'};
 assert.equal((await fetch(url+'/admin/data')).status,403);
 assert.equal((await fetch(url+'/admin/data',{headers:{...headers,'X-Forwarded-For':'127.0.0.1'}})).status,404);
 assert.equal((await fetch(url+'/admin/data',{headers:{...headers,Origin:'https://evil.invalid'}})).status,403);
 console.log('PASS local boundaries');
 browser=await chromium.launch({executablePath:process.env.EDGE_PATH||'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',headless:true,args:['--disable-background-networking']});
 const page=await browser.newPage({viewport:{width:1280,height:830}});page.setDefaultTimeout(12000);
 const errors=[];page.on('pageerror',e=>errors.push(e.message));page.on('console',msg=>{if(msg.type()==='error')console.log(msg.text())});
 await page.goto(url+'/admin');
 await page.waitForFunction(()=>document.querySelector('#online').textContent.startsWith('30 /')&&document.querySelector('.Paused'));
 await page.waitForTimeout(2000);
 await page.waitForFunction(()=>document.querySelector('#volumes').textContent.includes('房主查询'));
 const monitor=await browser.newPage();
 await monitor.goto(url+'/monitor');
 await monitor.waitForFunction(()=>document.querySelector('#volumes').textContent.includes('限流表溢出'));
 await monitor.close();
 console.log('PASS dashboard and monitor telemetry');
 const data=async()=>await (await fetch(url+'/admin/data',{headers})).json();
 let s=await data();assert.equal(s.data.rooms.length,4);
 assert(!/invite|agent|owner|email|SIM-|127\.0\.0\.1/i.test(JSON.stringify(s)));
 assert(s.data.rooms.some(r=>r.dps>0&&r.rps>0)&&s.data.history.some(r=>r.mbps&&r.upload));
 const r=s.data.rooms[0],link=url+'/admin/rooms/'+r.id+'/close';
 const post=(hdr)=>fetch(link,{method:'POST',headers:hdr}).then(r=>r.status);
 assert.equal(await post({...headers,'X-Orbit-Confirm':r.id+':1:Running'}),403);
 assert.equal(await post({...headers,Origin:url,'X-Orbit-Confirm':r.id+':3:Running'}),409);
 await page.screenshot({path:out+'/Admin.png',fullPage:true});
 for(const w of [940,820,390,320]){
 await page.setViewportSize({width:w,height:844});
 if(w===390)await page.screenshot({path:out+'/Admin-mobile.png'});
 assert(await page.evaluate(()=>document.body.scrollWidth<=innerWidth&&document.querySelector('.panel').scrollWidth<=document.querySelector('.panel').clientWidth+2),'overflow '+w);
 }
 console.log('PASS metrics, privacy, responsive layout, origin and stale command');
 await page.selectOption('#filter','Running'); assert.equal(await page.locator('tbody tr').count(),2);
 await page.fill('#query',r.id.slice(0,8));assert.equal(await page.locator('tbody tr').count(),1);
 await page.click('.close');await page.fill('#code','invalid');assert(await page.isDisabled('#confirm'));
 await page.click('#cancel');assert.equal((await data()).data.rooms.length,4);
 await page.click('.close');await page.fill('#code',r.id.slice(0,8));await page.click('#confirm');await page.waitForSelector('#toast');
 s=await data();assert.equal(s.data.rooms.length,3);assert(!s.data.rooms.some(x=>x.id===r.id));
 assert.deepEqual(errors,[]);console.log('PASS filter, cancel, close one room only');
 }catch(e){console.error(e);process.exitCode=1}
 finally{if(browser)await browser.close();server.stdin.end('stop\n');clearTimeout(timer)}
});