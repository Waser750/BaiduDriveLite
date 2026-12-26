'use strict';
// Read only selected root streams from Office 97–2003 compound files. No COM, macros or external links.
window.DriveLegacy = (() => {
 const MiB = 1024 * 1024, textLimit = 512 * 1024;
 const bad = '无法读取旧版 Office 文件，请检查格式或下载后打开。';
 const encrypted = '暂不支持预览加密的 Office 文件。';
 const tooLarge = '文档内容过多，请下载后打开。';
 const check = (ok, message=bad) => { if (!ok) throw new Error(message); };
 const view = b => new DataView(b.buffer,b.byteOffset,b.byteLength);
 const u16 = (v,p) => v.getUint16(p,true);
 const u32 = (v,p) => v.getUint32(p,true);
 const wide = new TextDecoder('utf-16le'), western = new TextDecoder('windows-1252');
 function chars(b,unicode) {
  if (unicode) return wide.decode(b);
  // BIFF and PPT compressed Unicode stores low bytes, not Windows-1252.
  let s = '';
  for (let i=0;i<b.length;i+=4096) s+=String.fromCharCode(...b.subarray(i,i+4096));
  return s;
 }
 function element(tag,cls,text) {
  const n = document.createElement(tag);
  if (cls) n.className = cls;
  if (text!==undefined) n.textContent = text;
  return n;
 }

 // MS-CFB. Follow only the root's sibling tree and reject loops or out-of-range references.
 function compound(bytes) {
  const v=view(bytes), end=0xfffffffe, free=0xffffffff;
  check(u32(v,0)===0xe011cfd0 && u32(v,4)===0xe11ab1a1 && u16(v,28)===0xfffe);
  const version=u16(v,26), shift=u16(v,30);
  check((version===3&&shift===9||version===4&&shift===12) && u16(v,32)===6 && u32(v,56)===4096);
  const block=2**shift, count=bytes.length/block-1;
  check(Number.isInteger(count) && count>=2);
  const sector = i => { check(i<count);return bytes.subarray((i+1)*block,(i+2)*block); };
  const numFat=u32(v,44), numDif=u32(v,72);
  check(numFat>0 && numFat<=Math.ceil(count/(block/4))+1 && numDif<=128);
  const refs=[], seen=new Set();
  function addFat(i) {
   check(i<count&&!seen.has(i));
   seen.add(i);refs.push(view(sector(i)));
  }
  for (let i=0;i<109&&refs.length<numFat;i++) addFat(u32(v,76+4*i));
  let dif=u32(v,68);
  for (let i=0;i<numDif;i++) {
   check(!seen.has(dif));seen.add(dif);
   const table=view(sector(dif));
   for(let p=0;p<block-4&&refs.length<numFat;p+=4) addFat(u32(table,p));
   dif=u32(table,block-4);
  }
  check(refs.length===numFat);
  const next = i => u32(refs[Math.floor(4*i/block)],4*i%block);
  let budget=bytes.length*2;
  function chain(start,size,unit=block,get=sector,link=next) {
   const dir=size===null, limit=dir?Math.min(MiB,budget):size;
   check(Number.isSafeInteger(limit)&&limit>=0&&limit<=budget);
   const parts=[], used=new Set();
   for (let i=start;i!==end;i=link(i)) {
    check(!used.has(i)&&parts.length*unit<limit);
    used.add(i);parts.push(get(i));
   }
   const length=dir?parts.length*unit:size;
   check(length<=budget && parts.length===Math.ceil(length/unit));
   budget-=length;
   const result=new Uint8Array(length);
   for(let i=0;i<parts.length;i++) result.set(parts[i].subarray(0,length-i*unit),i*unit);
   return result;
  }
  const dir=chain(u32(v,48),null), d=view(dir);
  check(dir[66]===5);
  const length = p => version===3?u32(d,p+120):Number(d.getBigUint64(p+120,true));
  const streams=new Map(), pending=[u32(d,76)], visited=new Set();
  while(pending.length) {
   const i=pending.pop();
   if(i===free) continue;
   check(i>0&&!visited.has(i)&&i<dir.length/128);
   visited.add(i);
   const p=i*128;
   pending.push(u32(d,p+68),u32(d,p+72));
   if(dir[p+66]!==2) continue;
   const n=u16(d,p+64);
   check(n>=4&&n<=64&&n%2===0);
   const key=wide.decode(dir.subarray(p,p+n-2)).toLowerCase();
   check(!streams.has(key));streams.set(key,p);
  }
  check(!streams.has('encryptedpackage')&&!streams.has('encryptioninfo'),encrypted);
  let mini, miniFat;
  return name => {
   const p=streams.get(name);
   check(p!==undefined);
   const n=length(p), start=u32(d,p+116);
   if(n>=4096) return chain(start,n);
   if(!mini) {
    mini=chain(u32(d,116),length(0));
    miniFat=view(chain(u32(v,60),u32(v,64)*block));
   }
   return chain(start,n,64,i=>{
    check(i*64+64<=mini.length);return mini.subarray(i*64,i*64+64);
   },i=>u32(miniFat,i*4));
  };
 }

 // MS-DOC. Only pieces belonging to ccpText, excluding headers, footnotes, and field instructions.
 function word(stream) {
  const b=stream('worddocument'), d=view(b);
  check(u16(d,0)===0xa5ec&&u16(d,2)>=0xc1,'仅支持 Word 97–2003 的二进制 DOC 文档。');
  const flags=u16(d,10);
  check(!(flags&0x8100),encrypted);
  const table=stream(flags&0x200?'1table':'0table'), t=view(table);
  const lw=34+u16(d,32)*2, pairs=lw+2+u16(d,lw)*4;
  check(u16(d,lw)>=4&&u16(d,pairs)>33);
  const total=u32(d,lw+14), target=Math.min(total,textLimit);
  const fc=pairs+2+33*8;
  let p=u32(d,fc);
  const stop=p+u32(d,fc+4);
  check(stop<=table.length);
  for (let i=0;p<stop&&table[p]===1;i++) {
   check(i<32768,tooLarge);
   p+=3+u16(t,p+1);
  }
  check(table[p]===2);
  const size=u32(t,p+1), n=(size-4)/12;
  p+=5;
  check(Number.isInteger(n)&&n>=1&&n<=65536&&p+size<=stop&&u32(t,p)===0);
  const parts=[];
  let at=0;
  for (let i=0;i<n&&at<target;i++) {
   const to=Math.min(target,u32(t,p+4*(i+1)));
   check(to>=at);
   const code=u32(t,p+(n+1)*4+8*i+2), narrow=!!(code&0x40000000);
   const offset=(code&0x3fffffff)/(narrow?2:1), end=offset+(to-at)*(narrow?1:2);
   check(Number.isInteger(offset)&&offset>=u32(d,24)&&end<=b.length);
   parts.push((narrow?western:wide).decode(b.subarray(offset,end)));
   at=to;
  }
  check(at===target);
  const fields=[];
  let hidden=0, text='';
  for(const c of parts.join('')) {
   if(c==='\x13') { fields.push(true);hidden++; }
   else if(c==='\x14') {
    if(fields.at(-1)) { fields[fields.length-1]=false;hidden--; }
   } else if(c==='\x15') { if(fields.pop()) hidden--; }
   else if(!hidden) text+=c;
   check(fields.length<=64,tooLarge);
  }
  text=text.replace(/[\r\v\f]/g,'\n').replace(/\x07/g,'\t').replace(/[\0-\x08\x0e-\x1f]/g,'').trim();
  check(text,'未找到可预览的正文。');
  return {text,note:total>target?'仅显示前 52 万字符的正文':'仅提取正文，省略图片和排版'};
 }

 // MS-PPT. Resolve the latest persisted objects rather than scanning old incremental saves.
 function slides(stream) {
  const current=view(stream('current user')), b=stream('powerpoint document'), d=view(b);
  check(u16(current,2)===4086);
  check(u32(current,12)!==0xf3d1c4df,encrypted);
  check(u32(current,12)===0xe391c05f);
  let operations=0, used=0;
  function rec(p,limit=b.length) {
   check(++operations<=100000,tooLarge);
   const head=u16(d,p), start=p+8, end=start+u32(d,p+4);
   check(end<=limit);
   return {type:u16(d,p+2),start,end,container:(head&15)===15,instance:head>>>4};
  }
  const refs=new Map(), edits=new Set();
  let edit=u32(current,16), docId;
  while(edit) {
   check(edits.size<128&&!edits.has(edit));edits.add(edit);
   const e=rec(edit);
   check(e.type===4085&&e.end>=edit+36);
   check(e.end<edit+40||u32(d,edit+36)===0,encrypted);
   docId??=u32(d,edit+24);
   const directory=rec(u32(d,edit+20));
   check(directory.type===6002||directory.type===6001);
   for(let p=directory.start;p<directory.end;) {
    const header=u32(d,p), id=header&0xfffff, count=header>>>20;
    p+=4;
    check(count&&p+4*count<=directory.end);
    operations+=count;check(operations<=100000,tooLarge);
    for(let i=0;i<count;i++,p+=4) if(!refs.has(id+i)) refs.set(id+i,u32(d,p));
   }
   edit=u32(d,edit+16);
  }
  check(refs.has(docId));
  const doc=rec(refs.get(docId));
  check(doc.type===1000);
  const pages=[];
  function add(r,page) {
   if(r.type!==4000&&r.type!==4008)return;
   used+=r.end-r.start;check(used<=2*textLimit,tooLarge);
   const raw=chars(b.subarray(r.start,r.end),r.type===4000);
   const text=raw.replace(/[\r\v]/g,'\n').replace(/[\0-\x08\x0e-\x1f]/g,'').trim();
   if(text)page.text.add(text);
  }
  function draw(r,page,depth) {
   check(depth<24,tooLarge);
   for(let p=r.start;p<r.end;) {
    const child=rec(p,r.end);p=child.end;
    if(child.container) draw(child,page,depth+1);
    else add(child,page);
   }
  }
  for(let p=doc.start;p<doc.end;) {
   const list=rec(p,doc.end);p=list.end;
   if(list.type!==4080||list.instance!==0)continue;
   let page;
   for(let q=list.start;q<list.end;) {
    const r=rec(q,list.end);q=r.end;
    if(r.type===1011) {
     check(pages.length<500,tooLarge);
     check(r.end-r.start>=4);
     page={id:u32(d,r.start),text:new Set()};
     pages.push(page);
    }else if(page)add(r,page);
   }
  }
  for(const page of pages) {
   if(refs.has(page.id)) {
    const slide=rec(refs.get(page.id));
    if(slide.type===1006)draw(slide,page,0);
   }
  }
  check(pages.some(p=>p.text.size),'未找到可提取的幻灯片文字。');
  return pages;
 }

 // BIFF8 shared strings can cross CONTINUE records, changing character width at the boundary.
 function sharedStrings(parts) {
  let i=0, p=0, budget=2*MiB;
  function take(n) {
   while(i<parts.length&&p===parts[i].length){i++;p=0;}
   check(i<parts.length&&p+n<=parts[i].length);
   const v=parts[i].subarray(p,p+n);p+=n;return v;
  }
  function skip(n) {
   while(n>0){
    check(i<parts.length);
    const span=Math.min(n,parts[i].length-p);
    n-=span;p+=span;
    if(p===parts[i].length){i++;p=0;}
   }
  }
  const unique=u32(view(take(8)),4), result=[];
  check(unique<=100000,tooLarge);
  for(let j=0;j<unique;j++){
   let remaining=u16(view(take(2)),0);
   const flags=take(1)[0], runs=flags&8?u16(view(take(2)),0):0, extra=flags&4?u32(view(take(4)),0):0;
   let unicode=flags&1, text='';
   budget-=remaining;check(budget>=0,tooLarge);
   while(remaining>0){
    if(p===parts[i].length)unicode=take(1)[0]&1;
    const width=unicode?2:1;
    const n=Math.min(remaining,Math.floor((parts[i].length-p)/width));
    check(n>0);
    text+=chars(take(n*width),unicode);
    remaining-=n;
   }
   skip(runs*4+extra);
   result.push(text);
  }
  return result;
 }
 function workbook(stream) {
  const b=stream('workbook'), d=view(b);
  check(u16(d,0)===0x809&&u16(d,4)===0x600,'仅支持 Excel 97–2003 的二进制 XLS 工作簿。');
  const pages=[];
  let strings=[], hasSst=false, p=0;
  for(let i=0;;i++){
   check(i<100000,tooLarge);
   const type=u16(d,p), n=u16(d,p+2), a=p+4;
   p=a+n;check(p<=b.length);
   check(type!==0x2f,encrypted);
   if(type===10)break;
   if(type===0x85&&n>=8&&!b[a+4]&&!b[a+5]){
    check(pages.length<256,tooLarge);
    const unicode=b[a+7]&1, end=a+8+b[a+6]*(unicode?2:1);
    check(end<=p&&b[a+6]<=31);
    pages.push({label:chars(b.subarray(a+8,end),unicode),offset:u32(d,a)});
   }
   if(type===0xfc){
    check(!hasSst);hasSst=true;
    const parts=[b.subarray(a,p)];
    while(p+4<=b.length&&u16(d,p)===0x3c){
     check(parts.length<8192,tooLarge);
     const end=p+4+u16(d,p+2);check(end<=b.length);
     parts.push(b.subarray(p+4,end));p=end;
    }
    strings=sharedStrings(parts);
   }
  }
  check(pages.length,'未找到可见的工作表。');
  const scratch=new DataView(new ArrayBuffer(8));
  function rk(p) {
   const code=u32(d,p);
   scratch.setUint32(4,code&~3,true);
   return ((code&2)?code>>2:scratch.getFloat64(0,true))/(code&1?100:1);
  }
  function table(page) {
   let p=page.offset, maxRow=-1,maxCol=-1,remaining=textLimit;
   const grid=new Map();
   function put(row,col,value){
    if(row>=200||col>=32)return;
    const text=String(value).slice(0,4096);
    remaining-=text.length;check(remaining>=0,tooLarge);
    grid.set(row*32+col,text);
    maxRow=Math.max(row,maxRow);maxCol=Math.max(col,maxCol);
   }
   check(u16(d,p)===0x809&&u16(d,p+6)===0x10);
   for(let i=0;i<100000;i++){
    const type=u16(d,p), n=u16(d,p+2), a=p+4;
    p=a+n;check(p<=b.length);
    if(type===10)break;
    if(n<6)continue;
    const row=u16(d,a),col=u16(d,a+2);
    if(row>=200||col>=32)continue;
    switch(type){
     case 0xfd: if(n>=10)put(row,col,strings[u32(d,a+6)]??'');break;
     case 0x203: if(n>=14)put(row,col,d.getFloat64(a+6,true));break;
     case 0x27e: if(n>=10)put(row,col,rk(a+6));break;
     case 0xbd:
      for(let j=0;col+j<32&&12+6*j<=n;j++)put(row,col+j,rk(a+6+j*6));
      break;
     case 0x205: if(n>=8)put(row,col,b[a+7]?'#错误':b[a+6]?'TRUE':'FALSE');break;
     case 6:
      if(n>=14&&u16(d,a+12)!==0xffff)put(row,col,d.getFloat64(a+6,true));
      else if(n>=14&&b[a+6]===1)put(row,col,b[a+8]?'TRUE':'FALSE');
      break;
     case 0x204:
      if(n>=9){
       const unicode=b[a+8]&1, end=a+9+u16(d,a+6)*(unicode?2:1);
       if(end<=p)put(row,col,chars(b.subarray(a+9,end),unicode));
      }
      break;
    }
   }
   if(maxRow<0)return element('pre','pv-text','预览范围内没有可显示的单元格。');
   const node=element('table','pv-table');
   for(let i=-1;i<=maxRow;i++){
    const tr=element('tr');
    tr.append(element('th','',i<0?'':String(i+1)));
    for(let j=0;j<=maxCol;j++){
     const column=(j>=26?'A':'')+String.fromCharCode(65+j%26);
     tr.append(i<0?element('th','',column):element('td','',grid.get(i*32+j)??''));
    }
    node.append(tr);
   }
   return node;
  }
  return {pages,table};
 }
 function paginate(pages,render,{tools,body,signal}) {
  const picker=element('select','pv-doc-picker');
  picker.setAttribute('aria-label','选择工作表或幻灯片');
  for(let i=0;i<pages.length;i++)picker.append(element('option','',(i+1)+' / '+pages.length+(pages[i].label?' · '+pages[i].label:'')));
  function show(i) {
   if(signal.aborted)return;
   body.replaceChildren(render(pages[i]));body.scrollTo(0,0);
  }
  if(pages.length>1) {
   picker.onchange=()=>{try{show(picker.selectedIndex);}catch{body.replaceChildren(element('pre','pv-text',bad));}};
   tools.replaceChildren(picker);
  }
  show(0);
 }
 const formats=new Set(['doc','dot','xls','xlt','ppt','pps','pot']);
 async function render(options) {
  const {ext,size,read,body,signal}=options;
  check(formats.has(ext)&&Number.isSafeInteger(size)&&size>=512);
  check(size<=32*MiB,'旧版 Office 文件超过 32 MiB，请下载后打开。');
  signal.throwIfAborted();
  const bytes=await read(0,size);
  signal.throwIfAborted();
  check(bytes.length===size);
  try {
   const stream=compound(bytes);
   if(ext==='doc'||ext==='dot') {
    const result=word(stream);
    body.replaceChildren(element('pre','pv-text',result.text));
    return result.note;
   }
   if(ext==='xls'||ext==='xlt') {
    const {pages,table}=workbook(stream);
    paginate(pages,table,options);
    return '前 200 行 × 32 列原始值，日期可能显示为数字，公式不重算';
   }
   paginate(slides(stream),page=>element('pre','pv-text',[...page.text].join('\n\n')||'此页没有可提取的文字。'),options);
   return '仅提取幻灯片文字，省略图片、排版和动画';
  }catch(err) {
   if(err instanceof RangeError||err instanceof TypeError)throw new Error(bad);
   throw err;
  }
 }
 return {supports:ext=>formats.has(ext),render};
})();
