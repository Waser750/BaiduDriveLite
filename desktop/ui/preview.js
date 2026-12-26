'use strict';
// One native ticket per preview. Tear down on every switch, including late IPC replies.
window.DrivePreview=(()=>{
 const MiB=1024*1024;
 let current,opening=Promise.resolve();
 const paths={
  left:'M15 5l-7 7 7 7',right:'M9 5l7 7-7 7',plus:'M5 12h14M12 5v14',minus:'M5 12h14',
  fit:'M9 4H4v5m11-5h5v5M4 15v5h5m6 0h5v-5',rotate:'M20 9a8 8 0 1 0-.6 8M20 3v6h-6',
  close:'M6 6l12 12M6 18L18 6',down:'M12 3v12m-5-5 5 5 5-5M4 16v4h16v-4',
  note:'M9 17V6l11-2v11M9 17a3 3 0 1 1-6 0 3 3 0 1 1 6 0M20 15a3 3 0 1 1-6 0 3 3 0 1 1 6 0',
  page:'M6 3h8l5 5v13H5V3zm8 0v6h5M9 13h6M9 17h4'
 };
 function glyph(key){
  const ns='http://www.w3.org/2000/svg',svg=document.createElementNS(ns,'svg'),path=document.createElementNS(ns,'path');
  svg.setAttribute('viewBox','0 0 24 24');svg.setAttribute('aria-hidden','true');svg.classList.add('pv-icon');
  path.setAttribute('d',paths[key]);svg.append(path);return svg;
 }
 function button(name,handle,key,label=''){
  const b=el('button','pv-action',label);
  if(key)b.prepend(glyph(key));b.title=name;b.setAttribute('aria-label',name);
  b.onclick=handle;return b;
 }
 function release(token){if(token)call('previewClose',{token}).catch(()=>{})}
 function dispose(view){
  if(!view)return;
  view.ctrl.abort();release(view.token);view.token=null;
 }
 function close(){
  const panel=current;if(!panel)return;
  current=null;dispose(panel.page);
  panel.dialog.close();panel.dialog.remove();
  if(panel.focus?.isConnected)panel.focus.focus({preventScroll:true});
 }
 function open(file,rows){
  if(!file||file.dir||current||$('box').open)return;
  const files=rows.filter(f=>!f.dir),start=files.indexOf(file);
  if(start<0)return;
  const dialog=el('dialog','pv'),head=el('div','pv-head'),title=el('div','pv-title'),
   name=el('strong','cut'),meta=el('span','pv-meta'),content=el('div','pv-content'),
   nav=el('div','pv-nav'),index=el('span'),status=el('div','pv-status');
  const panel=current={dialog,focus:document.activeElement};
  name.id='pv-name';dialog.setAttribute('aria-labelledby',name.id);
  dialog.setAttribute('aria-modal','true');status.setAttribute('role','status');
  title.append(name,meta);
  const prev=button('上一个文件',()=>show(at-1),'left'),next=button('下一个文件',()=>show(at+1),'right');
  nav.append(prev,index,next);nav.hidden=files.length<2;
  const save=button('下载当前文件',()=>{
   // A detached dialog can still receive a queued click after close or reopen.
   if(current!==panel||save.disabled)return;
   save.disabled=true;
   const f=files[at];close();download([f]).catch(fail);
  },'down','下载');
  save.classList.add('pv-save');
  const exit=button('关闭预览 (Esc)',close,'close');
  exit.autofocus=true;
  head.append(title,nav,save,exit);
  dialog.append(head,content,status);
  dialog.oncancel=e=>{e.preventDefault();close()};
  dialog.addEventListener('close',()=>{if(current===panel)close()});
  dialog.addEventListener('keydown',e=>{
   if(e.isComposing||e.target.isContentEditable||e.ctrlKey||e.altKey||e.shiftKey||e.metaKey||e.defaultPrevented||e.target.closest('input,select,video,audio,textarea'))return;
   if(['ArrowLeft','ArrowRight'].includes(e.key)&&!window.getSelection()?.toString()){
    e.preventDefault();
    if(panel.page.arrows)panel.page.arrows(e.key==='ArrowLeft'?-1:1);
    else if(content.querySelector('.pv-body')?.scrollWidth<=content.clientWidth)show(at+(e.key==='ArrowLeft'?-1:1));
   }
  });
  dialog.addEventListener('click',e=>{
   if(e.target!==dialog)return;
   const r=dialog.getBoundingClientRect();
   if(e.clientX<r.left||e.clientX>r.right||e.clientY<r.top||e.clientY>r.bottom)close();
  });
  document.body.append(dialog);dialog.showModal();
  let at;
  async function show(i){
   if(current!==panel||i<0||i>=files.length)return;
   at=i;const f=files[i];
   dispose(panel.page);
   const ctrl=new AbortController(),signal=ctrl.signal,page=panel.page={ctrl,signal};
   const ext=f.name.split('.').pop().toLowerCase(),body=el('div','pv-body'),tools=el('div','pv-tools');
   const spinner=el('div','pv-loading','正在打开…');
   name.textContent=f.name;name.title=f.name;name.dir='auto';
   meta.textContent=bytes(f.size);
   index.textContent=(at+1)+' / '+files.length;prev.disabled=!i;next.disabled=i===files.length-1;
   content.replaceChildren(body,tools,spinner);body.tabIndex=0;status.textContent='';
   const warn=(err,retry=true)=>{
    if(signal.aborted)return;
    page.arrows=null;dispose(page);spinner.remove();tools.replaceChildren();
    const message=el('div','pv-empty');
    message.append(glyph('page'),el('strong','','暂时无法预览'),el('span','',err));
    if(retry)message.append(button('重试',()=>show(i),'rotate','重试'));
    body.className='pv-body pv-center';body.replaceChildren(message);status.textContent='可下载后用本地应用打开';
   };
   async function read(offset,length){
    signal.throwIfAborted();
    if(!Number.isSafeInteger(offset)||!Number.isSafeInteger(length)||offset<0||length<0||offset+length>page.size||length>40*MiB)throw Error('预览范围超出限制');
    const out=new Uint8Array(length);
    for(let n=0;n<length;){
     const count=Math.min(2*MiB,length-n);
     const raw=await call('previewRead',{token:page.token,offset:offset+n,length:count});
     signal.throwIfAborted();
     if(typeof raw!=='string')throw Error('文件数据读取失败');
     if(Uint8Array.fromBase64)out.set(Uint8Array.fromBase64(raw),n);
     else{
      const str=atob(raw);for(let j=0;j<str.length;j++)out[n+j]=str.charCodeAt(j);
     }
     if(raw.length!==4*Math.ceil(count/3)||3*(raw.length/4)-(raw.endsWith('==')?2:raw.endsWith('=')?1:0)!==count)throw Error('返回的数据不完整');
     n+=count;
     if(length>2*MiB)spinner.textContent='正在读取 '+Math.round(100*n/length)+'%';
    }
    return out;
   }
   Object.assign(page,{ext,file:f,name:f.name,body,tools,read,button,glyph,warn,info:text=>{if(!signal.aborted)status.textContent=text}});
   if(f.size===0){warn('这是一个空文件。',false);return}
   try{
    // Serialize native opens so a slow previous selection cannot replace a new ticket.
    const request=opening.then(()=>{signal.throwIfAborted();return call('previewOpen',{file:f})});
    opening=request.then(()=>{},()=>{});
    const session=await request;
    if(signal.aborted){release(session?.token);return}
    Object.assign(page,session);
    if(!page.token||!Number.isSafeInteger(page.size)||page.size<=0||page.size!==Number(f.size))throw Error('文件已变化，请刷新列表');
    const provider=[DriveDocs,DriveLegacy,DriveFormats].find(p=>p.supports(ext))||DriveFormats;
    const note=await provider.render(page);
    if(!signal.aborted){spinner.remove();if(note)page.info(note)}
   }catch(e){
    if(signal.aborted)return;
    if(e?.code==='NEED_LOGIN'){close();fail(e);return}
    warn(/[\u4e00-\u9fff]/.test(e?.message||'')?e.message:'文件读取失败，或当前格式无法解析。');
   }
  }
  show(start);
 }
 return {open,close,get active(){return !!current}};
})();
