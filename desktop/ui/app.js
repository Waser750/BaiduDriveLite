'use strict';
const $=id=>document.getElementById(id);

let seqNo=0;const calls=new Map();
window.chrome.webview.addEventListener('message',({data})=>{
 const c=calls.get(data.id);if(!c)return;calls.delete(data.id);
 if(data.error)c.reject(Object.assign(new Error(data.error),{code:data.code}));else c.resolve(data.value);
});
function call(method,params={}){
 return new Promise((resolve,reject)=>{
  const id=++seqNo;calls.set(id,{resolve,reject});
  window.chrome.webview.postMessage({id,method,params});
 });
}
const paths={
 globe:'M21 12a9 9 0 1 1-18 0 9 9 0 0 1 18 0M3 12h18M12 3c5 5 5 13 0 18-5-5-5-13 0-18Z',
 direct:'M5 8h14l-4-4M19 16H5l4 4',
 smart:'M12 3l2.4 6.6L21 12l-6.6 2.4L12 21l-2.4-6.6L3 12l6.6-2.4Z',
 system:'M3 4h18v13H3zM8 21h8m-4-4v4',
 light:'M16 12a4 4 0 1 1-8 0 4 4 0 0 1 8 0M12 2v2m0 16v2M2 12h2m16 0h2M5 5l1.5 1.5m11 11L19 19M5 19l1.5-1.5m11-11L19 5',
 dark:'M20.8 14.1A9 9 0 0 1 9.9 3.2 9 9 0 1 0 20.8 14.1Z',
 files:'M3 6a2 2 0 0 1 2-2h5l2 3h7a2 2 0 0 1 2 2v9a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2zM3 10h18',
 transfers:'M7 3v17m-4-4 4 4 4-4M17 21V4m-4 4 4-4 4 4',
 trash:'M3 6h18M9 6V3h6v3M5 6l1 15h12l1-15M10 10v7m4-7v7',
 search:'M18 10a7.5 7.5 0 1 1-15 0 7.5 7.5 0 1 1 15 0M16 16l5 5',
 refresh:'M20 9a8 8 0 1 0-.6 8M20 3v6h-6',
 settings:'M10 3l-1 2-2 1-2-.3-2 3.5L4.5 11v2L3 15l2 3.5 2-.5 2 1 1 2h4l1-2 2-1 2 .5 2-3.5-1.5-2v-2L21 9l-2-3.5-2 .5-2-1-1-2zM15 12a3 3 0 1 1-6 0 3 3 0 0 1 6 0',
 down:'M12 3v12m-5-5 5 5 5-5M4 16v4h16v-4', up:'M12 16V4M7 9l5-5 5 5M4 16v4h16v-4',
 new:'M3 6a2 2 0 0 1 2-2h5l2 3h9v13H3zM12 10v7m-3.5-3.5h7',
 link:'M9 15l6-6M8 10l-3 3a4.25 4.25 0 0 0 6 6l3-3M16 14l3-3a4.25 4.25 0 0 0-6-6l-3 3',
 close:'M6 6l12 12M6 18L18 6', back:'M20 12H4m6-6-6 6 6 6',
 pause:'M8 5v14m8-14v14', play:'M6 4v16l13-8z', route:'M4 18l5-6 4 3 7-10M13 5h7v7'
};
function el(tag,cls='',text=''){
 const n=document.createElement(tag);n.className=cls;n.textContent=text;return n;
}
function icon(k){
 const s=document.createElementNS('http://www.w3.org/2000/svg','svg');
 s.setAttribute('viewBox','0 0 24 24');s.setAttribute('width',18);s.setAttribute('height',18);
 s.innerHTML='<path d="'+paths[k]+'" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round"/>';
 s.setAttribute('aria-hidden','true');return s;
}
function fileIcon(f){
 if(f.dir){
  const s=icon('files');s.setAttribute('width',28);s.setAttribute('height',28);
  s.innerHTML='<path fill="#efab35" d="M1 5q0-2 2-2h7l3 3h8q2 0 2 2v10q0 2-2 2H3q-2 0-2-2Z"/><path fill="#ffc857" d="M1 9h22v10q0 2-2 2H3q-2 0-2-2Z"/>';return s;
 }
 const ext=f.name.includes('.')?f.name.split('.').pop().toUpperCase():'';
 const n=el('span','file',ext.slice(0,3)||'···');
 n.style.background=({PDF:'#ee6461',ZIP:'#dd9440',RAR:'#dd9440','7Z':'#dd9440',MP4:'#8d75e4',MKV:'#8d75e4',MP3:'#e87e99',JPG:'#1cad9c',PNG:'#1cad9c',XLSX:'#38ad83',DOCX:'#367ee4'})[ext]||'#7a9bcd';
 return n;
}
function btn(label,fn,cls='',glyph,title=label){
 const b=el('button',cls,label);b.title=title;
 if(glyph)b.prepend(icon(glyph));
 b.onclick=async e=>{e.stopPropagation();b.disabled=true;try{await fn(e)}catch(err){fail(err)}finally{b.disabled=false}};return b;
}
function bytes(n){
 if(n==null||n<0)return '—';
 let i=0;while(n>=1024&&i<5){n/=1024;i++}
 return Number(n.toFixed(i?2:0))+' '+['B','KB','MB','GB','TB','PB'][i];
}
function date(t){
 if(!t)return '—';
 const d=new Date(t<1e11?t*1000:t), pad=n=>String(n).padStart(2,'0');
 return d.getFullYear()+'-'+pad(d.getMonth()+1)+'-'+pad(d.getDate())+' '+pad(d.getHours())+':'+pad(d.getMinutes());
}
function bar(done,total){const p=el('progress');p.max=total||1;p.value=done||0;return p}
const wait=ms=>new Promise(r=>setTimeout(r,ms));
let notice,modalId=0,locked=false,backToPreview=null;
function toast(msg){clearTimeout(notice);$('toast').textContent=msg;$('toast').hidden=false;notice=setTimeout(()=>$('toast').hidden=true,3500)}
function fail(e){
 if(e.code==='NEED_LOGIN'&&account){signIn('登录已过期，请重新授权');return}
 const msg=e.message||'操作失败，请重试';
 if($('box').open)$('error').textContent=msg;else toast(msg);
}
function closeBox(){
 if(locked)return;
 if($('body').querySelector('.themes'))applyTheme(prefs.theme);
 modalId++;backToPreview=null;$('box').close();$('body').replaceChildren();$('buttons').replaceChildren();
}
function modal(title,...nodes){
 backToPreview=null;
 $('box').querySelector('h3').textContent=title;$('body').replaceChildren(...nodes);
 $('buttons').replaceChildren();$('error').textContent='';
 if(!$('box').open)$('box').showModal();return ++modalId;
}
function actions(label,fn,cancel='取消',cls='primary'){
 const go=btn(label,async()=>{
  locked=true;$('close').disabled=true;$('error').textContent='';go.textContent='处理中…';
  for(const b of $('buttons').children)b.disabled=true;
  let ok=false;
  try{await fn();ok=true}finally{
   locked=false;$('close').disabled=false;go.textContent=label;
   if(go.isConnected)for(const b of $('buttons').children)b.disabled=false;
   if(ok&&go.isConnected)closeBox();
  }
 },cls);
 $('buttons').replaceChildren(btn(cancel,closeBox),go);return go;
}
function confirmOp(title,body,label,fn,danger=false){
 modal(title,el('p','',body));actions(label,fn,'取消',danger?'danger soft':'primary');
}
function line(a,b){
 if(b instanceof HTMLSelectElement&&typeof a==='string')b.setAttribute('aria-label',a);
 const n=el('div','pair');n.append(typeof a==='string'?el('span','',a):a,typeof b==='string'?el('span','sub',b):b);return n}
function select(options,value,glyphs){
 const s=el('select','pref-select');
 const rich=glyphs&&'HTMLSelectedContentElement' in window&&CSS.supports('appearance','base-select');
 if(rich){
  const face=el('button');face.type='button';
  face.append(el('selectedcontent'));s.append(face);
 }
 options.forEach((text,i)=>{
  const opt=new Option(text,i);
  if(rich)opt.prepend(icon(glyphs[i]));
  s.add(opt);
 });
 s.value=value;
 return s;
}
const home={fid:'/',name:'全部文件',dir:true}, views={files:'我的文件',transfers:'传输记录'};
let account=null,prefs={},view='files',trail=[home],rows=[],chosen=new Set(),page=1,keyword='',sort='updated_at:desc',request=0,loginId=0;
let jobs=[],syncing=false,filter='all';
const here=()=>trail.at(-1);
function identity(a){
 account=a;const name=a.nickname||'百度用户';
 $('nickname').textContent=name;$('avatar').textContent=Array.from(name)[0];$('tier').textContent=a.memberLabel||'已登录';
}
async function capacity(){
 const id=loginId;
 try{
  const q=await call('auth.quota'),a=await call('auth.status');
  if(id!==loginId||!a.loggedIn)return;
  identity(a);
  if(q.total>0&&q.used>=0)$('quota').replaceChildren(el('span','','网盘空间'),bar(q.used,q.total),bytes(q.used)+' / '+bytes(q.total));
 }catch{}
}
async function enter(a){
 loginId++;identity(a);
 prefs=await call('prefs');applyTheme(prefs.theme);$('login').hidden=true;$('shell').hidden=false;
 capacity();navigate('files');sync();
 if(a.skippedRecords)toast('有 '+a.skippedRecords+' 条传输记录无法读取，已保留原文件。请查看传输记录。');
}

function signIn(msg=''){
 DrivePreview.close();
 loginId++;request++;jobs=[];account=null;trail=[home];locked=false;closeBox();
 $('login').hidden=false;$('shell').hidden=true;
 for(const id of ['quota','nickname','tier','avatar','list','crumbs','tools','foot'])$(id).replaceChildren();
 $('loginForm').hidden=false;$('hint').textContent=msg||'请选择全盘授权。登录凭据使用当前 Windows 账号加密保存。';
 $('connect').disabled=false;
}
async function boot(){
 $('loginForm').hidden=true;$('reconnect').hidden=true;$('hint').textContent='正在恢复登录…';
 try{
  const a=await call('auth.verify');
  if(a.loggedIn)await enter(a);else signIn();
 }catch(e){signIn(e.message);$('reconnect').hidden=false}
}
$('loginForm').onsubmit=async e=>{
 e.preventDefault();$('connect').disabled=true;$('reconnect').hidden=true;
 $('hint').textContent='请在 Chrome 中选择全盘授权，完成后自动返回。';
 const key=$('key').value,secret=$('secret').value;
 $('key').value=$('secret').value='';
 try{await enter(await call('auth.login',{key,secret}))}catch(e){signIn(e.message)}
};
$('reconnect').onclick=boot;
const systemDark=matchMedia('(prefers-color-scheme: dark)');
function applyTheme(mode){
 const theme=['light','dark'].includes(mode)?mode:'system';
 document.documentElement.dataset.theme=theme;
 call('theme.preview',{dark:theme==='dark'||theme==='system'&&systemDark.matches}).catch(()=>{});
}
systemDark.addEventListener('change',()=>{
 if(document.documentElement.dataset.theme==='system')applyTheme('system');
});
applyTheme(document.documentElement.dataset.theme);
function themePicker(){
 const modes=el('div','themes');
 modes.setAttribute('role','radiogroup');modes.ariaLabel='外观';
 for(const [mode,text] of Object.entries({system:'跟随系统',light:'浅色',dark:'深色'})){
  const radio=el('input'),label=el('label');
  radio.type='radio';radio.name='theme';radio.value=mode;
  radio.checked=mode===document.documentElement.dataset.theme;
  radio.onchange=()=>applyTheme(mode);
  label.append(radio,icon(mode),text);modes.append(label);
 }
 return modes;
}
function preferences(){
 const themes=themePicker();
 let dir=prefs.downloadDir;
 const lanes=[1,2,4,8],output=el('p','',dir),seg=select(lanes.map(n=>n+' 路'),lanes.indexOf(prefs.downloadSegments));
 const route=select(['跟随系统代理','直连 · 系统解析','公网 IPv4','智能选路'],prefs.cdnFamily===6?3:prefs.cdnFamily===4?2:prefs.directDownload?1:0,['system','direct','globe','smart']);
 const hint=el('p','');
 route.onchange=()=>{hint.textContent=[
  '网盘请求遵循系统代理和例外规则，下载可能消耗代理流量。',
  '网盘请求跳过系统代理，下载使用系统解析。百度可见当前网络出口 IP。',
  '网盘请求直连，向阿里 DNS 查询百度下载域名，只用公网 IPv4 下载。百度可见出口 IP。',
  '用不同分片比较网卡 IPv6、IPv4、系统解析和系统代理。可绕过 TUN，也可能消耗代理流量。阿里 DNS 仅查询下载域名，百度可见出口 IP。'
 ][+route.value]};
 route.onchange();
 modal('设置',line('外观',themes),line('下载位置',btn('更改',async()=>{dir=await call('pickDir')||dir;output.textContent=dir},'text')),output,
  line('单文件并行下载',seg),line('网络模式',route),
  hint,
  el('p','','一次传输一个文件。新建、继续或重试时应用下载设置，关闭窗口会暂停任务。同名文件下载时自动编号，上传时停止。'));
 actions('保存',async()=>{
  prefs=await call('settings',{theme:themes.querySelector(':checked').value,downloadDir:dir,downloadSegments:lanes[+seg.value],directDownload:route.value==='1',cdnFamily:[0,0,4,6][+route.value]});
  if(view==='transfers')transferBar();toast('设置已保存');
 });
}
function userPanel(){
 modal('我的账号',line(account.nickname||'百度用户',account.memberLabel||'已登录'),el('p','','关闭窗口会保留账号授权和转存网页登录。'));
 $('buttons').append(btn('退出登录',()=>confirmOp('退出登录','将暂停传输，清除当前账号的本地授权和转存网页登录。已下载的分片会保留。','退出登录',async()=>{const r=await call('auth.logout');signIn(r?.warning)},true),'danger'),btn('完成',closeBox,'primary'));
}
function navigate(v){
 view=v;keyword='';$('query').value='';page=1;
 $('heading').textContent=views[v];$('search').hidden=v!=='files';
 for(const b of $('nav').children)b.classList.toggle('active',b.dataset.view===v);
 refresh();
}
function empty(msg,k='files',retry){
 const div=el('div','empty');div.append(icon(k),msg);if(retry)div.append(btn('重新加载',retry,'text'));$('list').replaceChildren(div);
}
function folder(path){trail=path;navigate('files')}
function crumbs(){
 const c=$('crumbs');c.replaceChildren();

 if(keyword){c.append(btn('返回',()=>folder(trail),'','back'),el('span','cut','搜索结果  /  '+keyword));return}
 if(trail.length>1)c.append(btn('',()=>folder(trail.slice(0,-1)),'','back','上一级'));
 trail.forEach((f,i)=>{
  if(i&&i<trail.length-3){if(i===1)c.append('…');return}
  if(i)c.append(' / ');
  const b=btn('',()=>folder(trail.slice(0,i+1)),'','',f.name);b.append(el('span','cut',f.name));c.append(b);
 });
}
function checkbox(label,fn){
 const c=el('input');c.type='checkbox';c.title=label;c.ariaLabel=label;c.onclick=e=>{e.stopPropagation();fn(c.checked)};return c;
}
function pick(i,yes){
 if(yes)chosen.add(i);else chosen.delete(i);
 const r=$('list').children[i];r.classList.toggle('selected',yes);r.firstChild.checked=yes;
}
function all(yes){rows.forEach((_,i)=>pick(i,yes));tools()}
function tools(){
 const toolbar=$('tools'),items=[...chosen].map(i=>rows[i]),num=items.length;
 toolbar.replaceChildren();
 const head=$('cols').firstChild;
 if(head){head.checked=num>0&&num===rows.length;head.indeterminate=num>0&&num<rows.length}
 if(!num){

  if(keyword){toolbar.append(el('span','sub','选择搜索结果进行操作'));return}
  toolbar.append(btn('上传',upload,'primary','up'),btn('新建文件夹',()=>naming(),'soft','new'),btn('链接转存',()=>shareBox(),'soft','link'));return;
 }
 toolbar.append(btn('已选 '+num,()=>all(false),'','close','取消选择'));

 if(num===1&&!items[0].dir)toolbar.append(btn('预览',()=>DrivePreview.open(items[0],rows),'soft'));
 toolbar.append(btn('下载',()=>download(items),'primary','down'),btn('移动',()=>destination(items,false)),btn('复制',()=>destination(items,true)));
 if(num===1)toolbar.append(btn('重命名',()=>naming(items[0])));
 toolbar.append(btn('删除',()=>confirmOp('删除',num===1?'确定将「'+items[0].name+'」删除？':'确定将选中的 '+num+' 项删除？','删除',()=>mutate('fs.remove',{fids:items.map(x=>x.fid)}),true),'danger','trash'));
}
function fileRows(data){
 rows=data.list||[];
 const cols=$('cols');cols.replaceChildren(checkbox('选择当前页',all));
 for(const [key,label] of [['file_name','文件名'],['size','大小'],['updated_at','修改时间']]){
  const active=sort.startsWith(key+':'),desc=sort.endsWith('desc');
  cols.append(keyword?el('span','',label):btn(label+(active?(desc?' ↓':' ↑'):''),()=>{sort=key+':'+(active&&desc?'asc':'desc');page=1;refresh()}));
 }
 $('list').replaceChildren();
 rows.forEach((f,i)=>{
  const r=el('div','row');
  const toggle=()=>{pick(i,!chosen.has(i));tools()};
  const check=checkbox(f.name,toggle);
  r.onclick=toggle;
  const open=()=>f.dir?folder(keyword?fullTrail(f):[...trail,f]):DrivePreview.open(f,rows);
  const name=btn('',open,'name','',f.dir?f.name:'预览 · '+f.name);
  name.append(fileIcon(f),el('span','cut',f.name));
  r.append(check,name,el('span','sub',f.dir?'—':bytes(f.size)),el('span','sub',date(f.updatedAt)));
  r.append(btn('',()=>download([f]),'quick','down','下载到 '+prefs.downloadDir));
  $('list').append(r);
 });
 if(!rows.length)empty(keyword?'没有匹配的文件':'文件夹为空','files');
 tools();
 const foot=$('foot');foot.replaceChildren(data.total>=0?'共 '+data.total+' 项':'本页 '+rows.length+' 项',el('span','spacer'));
 if(page>1)foot.append(btn('上一页',()=>{page--;refresh()}));
 if(data.hasMore||page>1)foot.append('第 '+page+' 页');
 if(data.hasMore)foot.append(btn('下一页',()=>{page++;refresh()}));
}
async function refresh(){
 const id=++request;chosen.clear();rows=[];
 for(const key of ['cols','tools','foot','crumbs','list'])$(key).replaceChildren();
 $('cols').hidden=view==='transfers';$('list').scrollTop=0;
 if(view==='transfers'){transferBar();renderJobs();return sync()}
 crumbs();empty('正在读取…');
 const method=keyword?'fs.search':'fs.list';
 try{
  const data=await call(method,{pdirFid:here().fid,keyword,page,size:100,sort:keyword?undefined:'file_type:asc,'+sort});
  if(id===request)fileRows(data);
 }catch(e){if(id===request){empty(e.message,'refresh',refresh);if(e.code==='NEED_LOGIN')fail(e)}}
}
async function mutate(method,p){
 const t=await call(method,p);
 if(t?.taskId&&!t.done){
  try{await call('fs.waitTask',{taskIds:[t.taskId],timeout:12000,interval:550})}
  catch(e){toast(e.message);refresh();return}
 }
 toast('操作完成');capacity();
 const version=request+1;
 await refresh();
 // The directory index sometimes lags a successful write.
 const stale=()=>method==='fs.mkdir'? !rows.some(r=>r.dir&&r.name===p.name)
  :method==='fs.rename'? rows.some(r=>r.fid===p.fid&&r.name!==p.name)

  :['fs.remove','fs.move'].includes(method)&&rows.some(r=>p.fids.includes(r.fid));
 const retry=async()=>{
  let expected=version;
  for(const delay of [850,1800]){
   if(!stale())break;
   await wait(delay);
   if(request!==expected||chosen.size||$('box').open||$('list').scrollTop)break;
   expected++;
   await refresh();
  }
 };
 retry().catch(fail);
}
function naming(f){
 const field=el('input');field.type='text';field.maxLength=255;field.value=f?.name||'';field.placeholder='输入名称';
 modal(f?'重命名':'新建文件夹',field);
 const go=actions(f?'保存':'创建',async()=>{
  const name=field.value.trim();if(!name||/[\\/]/.test(name))throw Error('请输入有效名称');
  await mutate(f?'fs.rename':'fs.mkdir',{name,fid:f?.fid,pdirFid:here().fid});
 });
 field.onkeydown=e=>{if(e.key==='Enter'&&!e.isComposing)go.click()};field.focus();field.select();
}
function destination(items,copy,picker=null){
 const inside=el('div','scroll'),where=el('div','flex');
 const id=modal(picker?'选择网盘文件夹':copy?'复制到':'移动到',where,inside);let path=[home],seq=0;
 const go=actions(picker?'保存到此目录':copy?'复制到这里':'移动到这里',()=>picker?picker.choose(path):mutate(copy?'fs.copy':'fs.move',{fids:items.map(f=>f.fid),toFid:path.at(-1).fid}));
 if(picker){
  backToPreview=picker.back;
  $('buttons').firstChild.replaceWith(btn('返回',picker.back));
  $('buttons').prepend(btn('新建文件夹',()=>createFolder(),'text','new'));
 }
 function createFolder(){
  const field=el('input');field.type='text';field.maxLength=255;field.placeholder='输入文件夹名称';
  const save=btn('创建',async()=>{
   const name=field.value.trim();
   if(!name||/[\\/]/.test(name))throw Error('请输入有效名称');
   const parent=path;
   const res=await call('fs.mkdir',{pdirFid:parent.at(-1).fid,name});
   if(id!==modalId||parent!==path)return;
   if(res.fid)await browse([...parent,{name,fid:res.fid,dir:true}]);
   else{await wait(850);if(id===modalId&&parent===path)await browse(parent)}
  },'text');
  const edit=el('div','flex');edit.append(field,save,btn('',()=>edit.remove(),'','close','取消创建'));
  $('body').querySelector('.newdir')?.remove();edit.classList.add('newdir');where.after(edit);
  field.onkeydown=e=>{if(e.key==='Enter'&&!e.isComposing)save.click()};field.focus();
 }
 async function browse(next,n=1){
  const key=++seq;go.disabled=true;inside.textContent='正在读取…';$('body').querySelector('.newdir')?.remove();$('error').textContent='';
  if(picker)$('buttons').firstChild.disabled=true;
  let data;
  try{data=await call('fs.list',{pdirFid:next.at(-1).fid,page:n,size:100})}
  catch(e){
   if(id!==modalId||seq!==key)return;
   inside.replaceChildren(btn('重试',()=>browse(next,n)),btn('返回根目录',()=>browse([home])));fail(e);return;
  }
  if(id!==modalId||seq!==key)return;
  path=next;where.replaceChildren();inside.replaceChildren();
  if(next.length>1)where.append(btn('',()=>browse(path.slice(0,-1)),'','back','上一级'));
  if(picker&&next.length>1)where.append(btn('根目录',()=>browse([home]),'text'));
  const caption=el('b','cut',path.at(-1).name);caption.title=path.map(f=>f.name).join(' / ');where.append(caption);
  for(const f of data.list.filter(f=>f.dir&&!items.some(x=>x.fid===f.fid))){
   const b=btn('',()=>browse([...path,f]));b.append(fileIcon(f),el('span','cut',f.name));inside.append(b);
  }
  if(!inside.children.length)inside.textContent='没有可选的子文件夹';
  if(n>1)inside.append(btn('上一页',()=>browse(path,n-1)));
  if(data.hasMore)inside.append(btn('下一页',()=>browse(path,n+1)));
  go.disabled=false;if(picker)$('buttons').firstChild.disabled=false;
 }
 browse(picker?.path||path).catch(e=>{if(id===modalId)fail(e)});
}

function fullTrail(f){
 const arr=[home];let path='';
 for(const name of f.fid.split('/').filter(Boolean)){path+='/'+name;arr.push({name,fid:path,dir:true})}
 return arr;
}
function upload(){
 modal('上传到「'+here().name+'」',el('p','','选择本地文件或整个文件夹。'));
 for(const folder of [false,true])$('buttons').append(btn(folder?'选择文件夹':'选择文件',async()=>{
  const id=loginId;const result=await call('upload',{folder,pdirFid:here().fid});
  if(result&&loginId===id){closeBox();filter='all';navigate('transfers')}
 },folder?'soft':'primary',folder?'files':'up'));
}
async function download(items){
 const id=loginId;
 const ids=await call('download',{items});
 if(id!==loginId)return;
 if(!ids?.length)throw Error('没有新任务，请检查传输记录');
 filter='all';navigate('transfers');
}
const stateNames={running:'传输中',pending:'排队中',paused:'已暂停',error:'失败',done:'已完成',canceled:'已取消',succeeded:'已存入网盘',failed:'离线失败',queued:'云端排队中'};
function transferBar(){
 $('tools').replaceChildren();
 if(account?.skippedRecords)$('tools').append(el('span','danger','未载入 '+account.skippedRecords+' 条记录，原文件已保留'));
 for(const [key,title] of Object.entries({all:'全部',download:'下载',upload:'上传'}))
  $('tools').append(btn(title,()=>{filter=key;transferBar();renderJobs()},filter===key?'soft':''));
 $('tools').append(el('span','spacer'),btn('下载目录',()=>call('openDir'),'','files'));
 $('crumbs').replaceChildren(btn(prefs.downloadSegments+(prefs.cdnFamily===6?' 路 · 智能选路':prefs.cdnFamily===4?' 路 · IPv4':prefs.directDownload?' 路直连':' 路 · 跟随系统代理'),preferences,'text','route'),el('span','cut',prefs.downloadDir));
}
async function control(t,action){
 await call('transfer.'+action,{id:t.id});await sync();
}
// Smooth short bursts over recent progress, independently per active download.
const samples=new Map();
function duration(seconds){
 const s=Math.max(1,Math.ceil(seconds));
 if(s<60)return s+' 秒';
 if(s<3600)return Math.floor(s/60)+' 分'+(s%60?' '+s%60+' 秒':'');
 if(s<86400)return Math.floor(s/3600)+' 小时'+(Math.floor(s/60)%60?' '+Math.floor(s/60)%60+' 分':'');
 return Math.floor(s/86400)+' 天'+(Math.floor(s/3600)%24?' '+Math.floor(s/3600)%24+' 小时':'');
}
function estimateDownloads(data,now=performance.now()){
 const active=new Set();
 for(const t of data){
  if(t.kind!=='download'||t.status!=='running'||t.verifyTotal>0||!(t.size>t.transferred))continue;
  active.add(t.id);
  let history=samples.get(t.id)||[];
  const last=history.at(-1);
  if(last&&(last.bytes>t.transferred||last.attempt!==t.attempts||now-last.time>5000))history=[];
  const moved=!history.length||last.bytes!==t.transferred;
  history.push({time:now,bytes:t.transferred,attempt:t.attempts,lastMove:moved?now:last.lastMove});
  while(history[0].time<now-8000)history.shift();
  samples.set(t.id,history);
  const elapsed=now-history[0].time;
  const stalled=now-history.at(-1).lastMove>=5000;
  const rate=elapsed>=1500?(t.transferred-history[0].bytes)*1000/elapsed:t.speed;
  t.remainingLabel=stalled?'等待数据':rate>0?'预计剩余 '+duration((t.size-t.transferred)/rate):'正在估算…';
  if(stalled)t.speed=0;
 }
 for(const key of samples.keys())if(!active.has(key))samples.delete(key);
}
function jobRow(t){

 const row=el('div','task'),info=el('div','spacer'),name=el('div','cut',t.name),status=t.status;
 name.title=t.remote;info.append(name);
 const verifying=t.verifyTotal>0,amount=verifying?t.verifyDone:t.transferred,total=verifying?t.verifyTotal:t.size;
 if(status!=='done')info.append(bar(amount,total));
 const msg=  (t.kind==='download'?'下载':'上传')+'  ·  '+(status==='done'?bytes(t.size):bytes(amount)+' / '+bytes(total))+(t.speed&&status==='running'&&!verifying?'  ·  '+bytes(t.speed)+'/s':'')+(t.remainingLabel?'  ·  '+t.remainingLabel:'');
 const fallback=t.fallback&&status==='running'?'已回退到'+t.fallback+'  ·  ':'';
 const detail=el('small','cut',t.error||(t.route?t.route+'  ·  ':fallback)+msg);detail.title=detail.textContent;if(t.error)detail.classList.add('danger');info.append(detail);

 const label=t.phase||stateNames[status]||status;
 row.append(icon(t.kind==='download'?'down':'up'),info,el('span','sub',verifying?'校验中':label));
  if(['pending','running'].includes(status))row.append(btn('',()=>control(t,'pause'),'','pause','暂停'));
  if(status==='paused')row.append(btn('继续',()=>control(t,'resume'),'text','play'));
  if(status==='error')row.append(btn('重试',()=>control(t,'retry'),'text','refresh'));
  if(status==='done'&&t.kind==='download')row.append(btn('',()=>call('openDir',{id:t.id}),'','files','打开所在目录'));
  if(['done','canceled'].includes(status))row.append(btn('',()=>control(t,'clear'),'','close','移除记录'));
  else row.append(btn('',()=>confirmOp('取消传输','取消「'+t.name+'」的传输并放弃进度？','取消传输',()=>control(t,'cancel'),true),'','close','取消传输'));
 return row;
}
function renderJobs(){
 const entries=jobs.filter(t=>filter==='all'||filter===t.kind);
 const list=$('list'),pos=list.scrollTop;
 list.replaceChildren(...entries.map(jobRow));list.scrollTop=pos;
 if(!entries.length)empty('暂无传输记录','transfers');
 $('foot').replaceChildren('共 '+entries.length+' 项',el('span','spacer'),'关闭窗口将暂停本地传输');
}
async function sync(){
 if(!account||syncing)return;
 const id=loginId;syncing=true;
 try{
  const data=await call('tasks');if(id!==loginId)return;
  estimateDownloads(data);
  if(data.some(t=>t.status==='done'&&t.kind==='upload'&&jobs.some(old=>old.id===t.id&&old.status!=='done'))){
   capacity();if(view==='files'&&!chosen.size&&!DrivePreview.active&&!$('box').open)refresh();
  }
  const changed=JSON.stringify(jobs)!==JSON.stringify(data);jobs=data;
  if(changed&&view==='transfers')renderJobs();
  const active=jobs.filter(t=>['pending','running'].includes(t.status)).length;
  $('nav').children[1].lastChild.textContent=views.transfers+(active?'  ·  '+active:'');
 }catch(e){if(view==='transfers')fail(e)}finally{syncing=false}
}
for(const [key,title] of Object.entries(views)){
 const b=btn(title,()=>{if(key==='files')trail=[home];navigate(key)},'',key);b.dataset.view=key;$('nav').append(b);
}
$('settings').append(icon('settings'));$('settings').onclick=preferences;
$('refresh').append(icon('refresh'));$('refresh').onclick=()=>{refresh();capacity()};
$('search').prepend(icon('search'));$('account').onclick=userPanel;
function dismiss(){if(!locked)(backToPreview||closeBox)()}
$('close').append(icon('close'));$('close').onclick=dismiss;
$('box').oncancel=e=>{e.preventDefault();dismiss()};
$('query').onkeydown=e=>{if(e.key==='Enter'&&!e.isComposing){keyword=e.target.value.trim();page=1;refresh()}};
$('query').oninput=e=>{if(!e.target.value&&keyword){keyword='';page=1;refresh()}};
document.addEventListener('keydown',e=>{
 if(DrivePreview.active){if(e.key==='F5')e.preventDefault();return}
 if(view==='files'&&e.code==='Space'&&!e.repeat&&!e.ctrlKey&&!e.altKey&&chosen.size===1&&!$('box').open&&!e.target.closest('button,input,textarea,select')){
  const file=rows[[...chosen][0]];
  if(file&&!file.dir){e.preventDefault();DrivePreview.open(file,rows);return}
 }
 if(e.key==='F5'){e.preventDefault();if(account&&!$('box').open)refresh()}
 if(!account||$('box').open||e.target.tagName==='INPUT')return;
 if(e.ctrlKey&&e.key==='f'&&view==='files'){e.preventDefault();$('query').focus()}
 if(view==='transfers'||!rows.length)return;
 if(e.ctrlKey&&e.key==='a'){e.preventDefault();all(true)}
 if(e.key==='Escape')all(false);
 if(e.key==='F2'&&view==='files'&&chosen.size===1)naming(rows[[...chosen][0]]);
});
setInterval(sync,1000);boot();
