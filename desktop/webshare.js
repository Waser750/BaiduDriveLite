// This function runs only inside the separate pan.baidu.com view. Never return session data.
async function webShare(p) {
 if(location.origin!=='https://pan.baidu.com')return {error:'请回到百度网盘分享页'};
 const digits=v=>/^\d{1,24}$/.test(String(v??''))&&String(v)!=='0';
 const parse=text=>JSON.parse(text.replace(/("(?:fs_id|share_id|shareid|share_uk|uk|task_id|to_fs_id)"\s*:\s*)(\d+)(?=\s*[,}])/g,'$1"$2"'));
 const fetchData=async(path,q,form)=>{
  const u=new URL(path,location.origin);
  u.search=new URLSearchParams(q);
  const r=await fetch(u,{credentials:'same-origin',mode:'same-origin',cache:'no-store',redirect:'error',
   signal:AbortSignal.timeout(16000),method:form?'POST':'GET',body:form?new URLSearchParams(form):undefined});
  if(!r.ok)throw Error('HTTP');
  return parse(await r.text());
 };
 const error=(n,reply={})=>{
  const num=Number(n);
  if(num===-6||num===-1)return {error:'请先在独立窗口登录同一个百度网盘账号',login:true};
  if([132,-19,-62,8001].includes(num))return {error:'百度要求安全验证。请在分享页完成验证后重试',verify:true};
  if([-9,-12].includes(num))return {error:'提取码有误或链接已失效，请核对后重试',verify:true};
  if(num===-7)return {error:'分享已失效或被取消'};
  if(num===-21)return {error:'百度未返回分享列表（-21），请打开分享页核对访问条件',verify:true};
  if(num===-30||reply.duplicated?.length||reply.info?.some?.(i=>Number(i.errno)===-30))return {error:'目标位置已有同名文件，请更换目录并检查是否部分转存'};
  return {error:'百度网页未完成请求，请在分享页核实（'+(Number.isFinite(num)?num:'响应异常')+'）',verify:true};
 };
 const common={web:'1',clienttype:'0',channel:'chunlei',app_id:'250528'};
 const data=window.yunData||{};
 const scripts=Array.from(document.scripts).map(x=>x.textContent).filter(x=>x.includes('shareid')||x.includes('share_uk')).join('\n');
 const field=key=>String(data[key]??(scripts.match(new RegExp('["\\x27]?\\b'+key+'["\\x27]?\\s*:\\s*["\\x27]?(\\d+)'))||[])[1]??'');
 const pageId=field('shareid'),owner=field('share_uk');
 const locked=location.pathname==='/share/init'||document.title.includes('提取码');
 const restricted=()=>/此链接分享内容可能因为涉及[^。\n]{1,100}无法访问/.test(document.body?.innerText||'');
 if(p.action==='probe')return {locked,hasId:digits(pageId)&&digits(owner),titleOk:document.title.includes('百度网盘'),restricted:restricted()};
 let token=data.bdstoken||'';
 if(p.action==='save'||p.action==='poll'||p.action==='account'){
  const account=await fetchData('/api/gettemplatevariable',{...common,fields:JSON.stringify(['uk','islogin','bdstoken'])});
  const a=account.result;
  if(!a||!digits(a.uk)||!a.bdstoken)return error(-6);
  if(String(a.uk)!==p.user)return {error:'网页账号与纯净版不同。请切换网页账号后再保存',login:true};
  if(p.action==='account')return {matched:true};
  token=a.bdstoken;
 }
 common.bdstoken=token;
 if(p.action==='list'){
  if(p.verify&&locked){
   if(!p.code)return {error:'此链接需要四位提取码',verify:true};
   if(!digits(pageId)||!digits(owner))return {error:'网页未能识别分享，请在分享页验证',verify:true};
   const r=await fetchData('/share/verify',{shareid:pageId,uk:owner,t:Date.now(),clienttype:'1'},
    {pwd:p.code,vcode:'',vcode_str:'',bdstoken:token});
   if(Number(r.errno)!==0)return {...error(r.errno),stage:'verify',errno:Number(r.errno)};
  }
  const q={...common,page:p.page,num:100,order:'name',desc:0,showempty:0,view_mode:1};
  if(p.dir)Object.assign(q,{uk:p.owner,shareid:p.share,dir:p.dir});
  else Object.assign(q,{shorturl:p.key.slice(1),root:1});
  const result=await fetchData('/share/list',q);
  if(Number(result.errno)!==0){
   if(Number(result.errno)===-21&&restricted())return {error:'百度分享页提示内容受限，无法访问。请更换可用的分享链接',stage:'list',errno:-21};
   return {...error(result.errno),stage:'list',errno:Number(result.errno)};
  }
  const share=String(result.share_id||result.shareid||p.share||pageId);
  const from=String(result.uk||p.owner||owner);
  if(!digits(share)||!digits(from)||!Array.isArray(result.list))return {error:'分享信息不完整，请在分享页验证',verify:true};
  const list=result.list.map(item=>({id:String(item.fs_id),name:String(item.server_filename??''),path:String(item.path??''),
   dir:Number(item.isdir)===1,size:Number(item.size||0)}));
  if(!list.every(i=>digits(i.id)&&i.name&&i.path.startsWith('/')&&Number.isSafeInteger(i.size)&&i.size>=0))
   return {error:'网页文件信息不完整，请打开分享页核对'};
  return {share,owner:from,list,more:result.has_more!=null?Number(result.has_more)===1:list.length===100};
 }
 const q={...common,shareid:p.share,from:p.owner};
 if(p.action==='save'){
  if(!p.ids.length||!p.ids.every(digits)||!p.path.startsWith('/'))return {error:'请选择文件及目标目录'};
  const result=await fetchData('/share/transfer',q,{fsidlist:'['+p.ids.join(',')+']',path:p.path,ondup:'fail'});
  if(Number(result.errno)!==0)return {...error(result.errno,result),rejected:true};
  const task=String(result.task_id||'0');
  if(task!=='0'&&!digits(task))return {error:'任务编号异常，请核对保存目录'};
  return {task};
 }
 if(p.action==='poll'){
  const result=await fetchData('/share/taskquery',{...q,taskid:p.task});
  if(Number(result.errno)!==0)return error(result.errno,result);
  if(Number(result.task_errno||0)!==0||['fail','failed'].includes(result.status))return {error:'百度报告转存失败，请核对目标目录'};
  return {done:['success','completed','done'].includes(result.status),progress:String(result.progress||'').slice(0,10)};
 }
 return {error:'未知转存操作'};
}
