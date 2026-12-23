const{chromium}=require('playwright'),http=require('node:http'),fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict');
(async()=>{
const source=path.resolve(__dirname,'../extension'),profile=path.resolve(process.argv[2]),artifacts=path.resolve(process.argv[3]);fs.mkdirSync(profile,{recursive:true});fs.mkdirSync(artifacts,{recursive:true});
const server=http.createServer((req,res)=>{if(req.url==='/'){res.setHeader('Content-Type','text/html');return res.end('<!doctype html><title>Queue test</title>');}const file=path.resolve(source,'.'+req.url);if(!file.startsWith(source+path.sep)||!fs.existsSync(file)){res.statusCode=404;return res.end();}res.setHeader('Content-Type','text/javascript');res.end(fs.readFileSync(file));});await new Promise(r=>server.listen(0,'127.0.0.1',r));const url='http://127.0.0.1:'+server.address().port;
let browser;
try{
browser=await chromium.launchPersistentContext(profile,{headless:true,channel:'msedge'});let page=await browser.newPage();await page.goto(url);
await page.evaluate(async()=>{const q=await import('/queue.mjs');await q.updateState(()=>({pausedUntil:1900000000000,leaseUntil:1900000000010,position:12}));await q.enqueue({key:'old',priority:1,createdAt:1,chat:{id:'old'}});await q.enqueue({key:'new',priority:0,createdAt:2,chat:{id:'new'}});if((await q.oldest()).key!=='new')throw Error('priority');});
await browser.close();browser=await chromium.launchPersistentContext(profile,{headless:true,channel:'msedge'});page=await browser.newPage();await page.goto(url);
const result=await page.evaluate(async()=>{const q=await import('/queue.mjs');const state=await q.getState(),first=await q.oldest(),before=await q.count();let aborted=false;try{await q.confirm('new',()=>{throw Error('simulated failure');});}catch{aborted=true;}if(!aborted||(await q.count())!==2||(await q.getState()).position!==12)throw Error('non-atomic failure');await q.confirm('new',s=>({...s,position:13}));if((await q.getState()).position!==13)throw Error('non-atomic confirmation');const second=await q.oldest(),after=await q.count();return{state,first:first.key,before,second:second.key,after};});
assert.equal(result.state.position,12);assert.equal(result.state.pausedUntil,1900000000000);assert.equal(result.first,'new');assert.equal(result.before,2);assert.equal(result.second,'old');assert.equal(result.after,1);
console.log('PASS IndexedDB restart persistence, cooldown persistence, new-event priority, acknowledgment removes only confirmed item, aborted confirmation retains record and progress, successful confirmation is atomic');fs.writeFileSync(path.join(artifacts,'indexeddb-result.json'),JSON.stringify({passed:6},null,2));
}finally{if(browser)await browser.close();await new Promise(r=>server.close(r));}
})().catch(e=>{console.error(e);process.exitCode=1;});

