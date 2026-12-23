(()=>{
  const pending=new Map();
  const restricted=location.hostname==='claude.ai'||location.hostname==='chatgpt.com';
  let policy={capture:!restricted,requests:!restricted};
  async function refreshPolicy(){
    try{policy=await chrome.runtime.sendMessage({type:'capture-policy'})||{capture:false,requests:false};}
    catch{policy={capture:false,requests:false};}
    window.postMessage({alexishArchive:'collection-policy',...policy},location.origin);
    return policy;
  }
  chrome.storage.onChanged.addListener((changes,area)=>{if(area==='local'&&(changes.connections||changes.config))refreshPolicy();});
  refreshPolicy();
  window.addEventListener('message',e=>{
    if(e.source!==window||e.origin!==location.origin)return;const d=e.data;
    if(d?.alexishArchive==='captured'&&policy.capture)chrome.runtime.sendMessage({type:'capture',...d}).then(result=>{if(d.ack)window.postMessage({alexishArchive:'ack',id:d.ack,...result},location.origin);}).catch(()=>{if(d.ack)window.postMessage({alexishArchive:'ack',id:d.ack,ok:false},location.origin);});
    if(d?.alexishArchive==='result'&&pending.has(d.id)){const done=pending.get(d.id);pending.delete(d.id);done(d);}
  });
  chrome.runtime.onMessage.addListener((m,_,respond)=>{
    if(m.type!=='request')return;
    refreshPolicy().then(current=>{
      if(!current.requests){respond({status:0,text:'',policyBlocked:true});return;}
      const id=crypto.randomUUID();pending.set(id,respond);window.postMessage({alexishArchive:'request',id,path:m.path,method:m.method,body:m.body,binary:m.binary,assetKey:m.assetKey,rpc:m.rpc,rpcData:m.rpcData},location.origin);
      setTimeout(()=>{if(pending.has(id)){pending.delete(id);respond({status:0,text:''});}},m.binary?30*60*1000:65000);
    });return true;
  });
})();
