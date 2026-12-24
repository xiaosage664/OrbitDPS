const cp=require('child_process'),fs=require('fs'),path=require('path'),assert=require('node:assert/strict');
const exe=path.resolve('out/v'+require('fs').readFileSync('VERSION','utf8').trim()+'/Server/OrbitServer.exe'),data=fs.mkdtempSync(path.join(require('os').tmpdir(),'orbit-admin-'));
async function start(args,env={}){
 let server=cp.spawn(exe,['--port','0','--stop-on-stdin',...args],{windowsHide:true,env:{...process.env,...env}});
 server.stderr.pipe(process.stderr);
 let url=await new Promise((ok,err)=>{server.stdout.once('data',line=>ok(String(line).match(/http:\/\/127\.0\.0\.1:\d+/)[0]));server.once('exit',()=>err('early exit'))});
 return {url,stop:()=>new Promise(ok=>{server.once('exit',ok);server.stdin.end('stop\n')})}
}
(async()=>{
const headers={'X-Orbit-Admin':'1'};
let s=await start(['--admin-local','--data',data]);
try{
 let rooms=async()=> (await (await fetch(s.url+'/admin/data',{headers})).json()).data.rooms;
 let create=async()=> (await fetch(s.url+'/rooms',{method:'POST',headers:{'X-Orbit':'1'}})).json();
 const a=await create(),b=await create();
 assert.equal((await rooms()).length,2);
 assert.equal((await fetch(s.url+'/admin/rooms/'+a.id+'/close',{method:'POST',headers:{...headers,Origin:s.url,'X-Orbit-Confirm':a.id+':1:Ready'}})).status,204);
 await s.stop();s=await start(['--admin-local','--data',data]);assert.deepEqual((await rooms()).map(r=>r.id),[b.id]);console.log('PASS only surviving room restored');
 await s.stop();s=await start([]);assert.equal((await fetch(s.url+'/admin/data',{headers})).status,404);console.log('PASS admin disabled by default');
 await s.stop();s=await start(['--public-host','rooms.example.com','--data',data],{ORBIT_ACCESS_TEAM:'demo.cloudflareaccess.com',ORBIT_ADMIN_HOST:'monitor.example.com',ORBIT_ACCESS_AUD:'a'.repeat(64),ORBIT_ADMIN_EMAILS:'admin@example.com'});
 const test=(host,source)=>new Promise((ok,err)=>{require('http').get(s.url+'/admin/data',{headers:{...headers,Host:host,'X-Orbit-Source':source,'X-Forwarded-Proto':'https','CF-Connecting-IP':'192.0.2.22','Cf-Access-Authenticated-User-Email':'admin@example.com'}},res=>{ok(res.statusCode);res.resume()}).on('error',err)});
 assert.equal(await test('monitor.example.com','104.16.1.1'),403);assert.equal(await test('monitor.example.com','192.0.2.1'),404);assert.equal(await test('rooms.example.com','104.16.1.1'),404);console.log('PASS public middleware blocks unsigned, direct and player-domain requests')
}finally{await s.stop();fs.rmSync(data,{recursive:true,force:true,maxRetries:5})}
})().catch(e=>{console.error(e);process.exitCode=1})