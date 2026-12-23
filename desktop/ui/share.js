'use strict';
function shareBox(){
 const state={text:'',code:'',session:'',auto:false,picked:new Map(),target:[...trail],stack:[{name:'分享内容',dir:'',page:1}]};
 const login=loginId;
 const path=()=>state.target.at(-1).fid;
 async function web(signIn){
  const id=modalId;
  await call('share.web',{login:signIn,text:state.text});
  if(id!==modalId||login!==loginId)return;
  capacity();if(view==='files')refresh();
  toast(signIn?'已返回，请继续预览或确认转存':'已刷新当前目录，请核对保存结果');
 }
 const ensure=r=>{if(r.error)throw Error(r.error);return r};
 function paste(){
  const text=el('textarea');text.placeholder='粘贴百度网盘链接，或包含提取码的整段分享文字';text.maxLength=8192;text.rows=4;text.value=state.text;
  text.autocomplete='off';text.spellcheck=false;text.ariaLabel='分享链接';
  const code=el('input','shareCode');code.type='text';code.maxLength=4;code.placeholder='可选';code.value=state.code;code.autocomplete='off';code.ariaLabel='提取码';
  const note=el('small','sub','支持 pan.baidu.com 链接，自动识别提取码');
  const id=modal('链接转存',text,note,line('提取码',code),
   el('p','sub','首次转存请用同一百度账号网页登录。重启后会保留登录，主动退出账号时清除。百度要求验证时需重新登录。'));
  let stamp=0;
  text.oninput=async()=>{
   const version=++stamp;code.value='';note.textContent='';
   if(!text.value.trim())return;
   try{
    const parsed=await call('share.inspect',{text:text.value});
    if(version!==stamp||modalId!==id)return;
    code.value=parsed.code;note.textContent=parsed.code?'已识别分享链接和提取码':'已识别分享链接';
   }catch(e){if(version===stamp&&modalId===id)note.textContent=e.message}
  };
  code.oninput=()=>stamp++;
  const saveText=()=>{state.text=text.value.trim();state.code=code.value.trim()};
  const go=actions('预览文件',async()=>{
   saveText();const r=ensure(await call('share.preview',{text:state.text,code:state.code}));
   if(modalId!==id||login!==loginId)return;
   state.stack=[{name:'分享内容',dir:'',page:1}];state.picked.clear();state.session=r.session;state.data=r;preview();
  });
  $('buttons').prepend(btn('打开分享页',()=>{saveText();return web(false)},'text'),btn('网页登录',()=>web(true),'text'));
  text.onkeydown=code.onkeydown=e=>{if(e.key==='Enter'&&!e.isComposing&&(e.ctrlKey||e.target===code)){e.preventDefault();go.click()}};
  text.focus();
 }
 function preview(){
  const current=state.stack.at(-1),data=state.data;
  const where=el('div','flex'),items=el('div','scroll shareList'),nav=el('div','flex');
  const dest=btn('',()=>destination([],false,{path:state.target,back:preview,choose:next=>{state.target=next;preview()}}),'text shareDest','files','更改保存目录');
  dest.append(el('span','cut',path()==='/'?'全部文件':path()),el('span','','更改'));
  const id=modal('选择转存文件',where,items,nav,line('保存到',dest));
  backToPreview=paste;
  let seq=0;
  const list=async next=>{
   const req=++seq,entry=next.at(-1);
   $('error').textContent='';items.setAttribute('aria-busy','true');
   try{
    const r=ensure(await call('share.list',{session:state.session,dir:entry.dir,page:entry.page}));
    if(id!==modalId||req!==seq)return;
    state.data=r;state.stack=next;preview();
   }finally{items.removeAttribute('aria-busy')}
  };
  if(state.stack.length>1)where.append(btn('',()=>list(state.stack.slice(0,-1)),'','back','上一级'));
  const allBox=checkbox('全选本页',checked=>{
   for(const f of data.list)if(checked)state.picked.set(f.id,f);else state.picked.delete(f.id);
   preview();
  });
  where.append(allBox,el('b','cut',current.name),el('span','spacer'),el('small','sub','本页 '+data.list.length+' 项'));
  const turn=n=>list([...state.stack.slice(0,-1),{...current,page:n}]);
  if(current.page>1)nav.append(btn('上一页',()=>turn(current.page-1),'text'));
  if(data.more||current.page>1)nav.append(el('small','sub','第 '+current.page+' 页'));
  if(data.more)nav.append(btn('下一页',()=>turn(current.page+1),'text'));
  nav.append(el('span','spacer'),btn('清空选择',()=>{state.picked.clear();preview()},'text'));
  const go=btn('下一步',()=>confirm(),'primary');
  const count=el('span','sub spacer');
  function update(){
   const checked=data.list.filter(f=>state.picked.has(f.id)).length;
   allBox.checked=checked>0&&checked===data.list.length;allBox.indeterminate=checked>0&&!allBox.checked;
   count.textContent='已选 '+state.picked.size+' 项';
   go.disabled=!state.picked.size||state.picked.size>100;
   $('error').textContent=state.picked.size>100?'每次最多转存 100 项，请分批保存':'';
  }
  for(const f of data.list){
   const row=el('div','flex');
   const check=checkbox(f.name,yes=>{if(yes)state.picked.set(f.id,f);else state.picked.delete(f.id);update()});
   check.checked=state.picked.has(f.id);
   const b=btn('',()=>f.dir?list([...state.stack,{dir:f.path,name:f.name,page:1}]):check.click(),'spacer','',f.name);
   b.append(fileIcon(f),el('span','cut',f.name));
   row.append(check,b,el('small','sub',f.dir?'文件夹':bytes(f.size)));items.append(row);
  }
  if(!data.list.length)items.textContent='此页没有文件';
  $('buttons').replaceChildren(count,btn('返回',paste),go);update();
 }
 function confirm(){
  const entries=Array.from(state.picked.values());
  const items=el('div','scroll');
  for(const f of entries)items.append(el('p','cut',f.path));
  const auto=checkbox('转存后自动下载',v=>state.auto=v);auto.checked=state.auto;
  const label=el('label','flex');label.append(auto,'转存后自动下载');label.title=prefs.downloadDir;
  modal('确认转存 '+entries.length+' 项',items,el('p','','保存到 '+path()),label,el('small','sub','目标已有同名文件时停止。请核对目录和文件来源。'));
  backToPreview=preview;
  const go=actions('确认转存',async()=>{
   auto.disabled=true;
   let result;
   try{result=await call('share.save',{session:state.session,ids:entries.map(f=>f.id),path:path()})}finally{auto.disabled=false}
   if(result.ambiguous){resultView(result.error,false);return}
   ensure(result);await progress();
  },'返回');
  $('buttons').firstChild.replaceWith(btn('返回',preview));
  $('buttons').prepend(btn('网页登录',()=>web(true),'text'));
 }
 function resultView(message,again){
  modal('转存结果',el('p','',message),el('p','sub','目标目录 '+path()));
  $('buttons').replaceChildren(btn('关闭',closeBox),btn('查看保存目录',()=>{closeBox();capacity();folder(state.target)},'primary'));
  if(again)$('buttons').prepend(btn('再次核对',progress,'text'));
 }
 async function progress(){
  const info=el('p','','正在核对百度转存结果…');
  const id=modal('转存进度',info,el('small','sub','关闭此窗口后，百度已受理的任务仍可继续。'+(state.auto?'提前关闭会停止后续自动下载。':'')));
  $('buttons').replaceChildren(btn('关闭',closeBox));
  async function poll(){
   for(let i=0;i<10;i++){
    if(id!==modalId||loginId!==login)return;
    let r;
    try{r=await call('share.status',{session:state.session})}
    catch(e){if(id===modalId)resultView(e.message+'。请核对目录后再操作。',true);return}
    if(id!==modalId||loginId!==login)return;
    if(r.error){resultView(r.error+'。请核对目录后再操作。',true);return}
    if(r.done){
     capacity();refresh();
     if(state.auto&&r.items?.length===r.total){
      info.textContent='已核对转存结果，正在添加下载任务…';
      try{await download(r.items);if(id===modalId){closeBox();toast('已转存并添加下载任务')} }
      catch(e){if(id===modalId)resultView('转存已完成，下载未能入队。'+e.message,false)}
     }else resultView('已在目标目录核对 '+r.count+' 项。',false);
     return;
    }
    info.textContent=r.pending?'百度正在转存 '+(r.progress||''):'已核对 '+r.count+' / '+r.total+' 项，正在等待目录更新…';
    await wait(i<3?1200:2600);
   }
   if(id===modalId)resultView('百度已受理，暂未核对全部文件。请稍后查看保存目录。',true);
  }
  poll().catch(fail);
 }
 paste();
}
