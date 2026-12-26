'use strict';
window.DriveFormats=(()=>{
 const MiB=1024*1024;
 const images={png:'png',apng:'apng',jpg:'jpeg',jpeg:'jpeg',jpe:'jpeg',jfif:'jpeg',pjpeg:'jpeg',pjp:'jpeg',bmp:'bmp',dib:'bmp',gif:'gif',webp:'webp',avif:'avif',ico:'x-icon',cur:'x-icon',svg:'svg+xml',heic:'heic',heif:'heif',jxl:'jxl'};
 const video='mp4 m4v mov webm mkv ogv 3gp 3g2 avi mpeg mpg ts m2ts mp4v f4v qt wmv 3gpp flv'.split(' ');
 const audio='mp3 mp2 mpga m4a m4b m4p aac wav wave flac ogg oga opus weba amr aiff aif wma mka'.split(' ');
 const fonts='ttf otf woff woff2'.split(' ');
 function small({size},limit){
  if(size>limit*MiB)throw Error('此格式最多预览 '+limit+' MiB，请下载后打开。');
 }
 function objectURL(p,blob){
  p.signal.throwIfAborted();
  const url=URL.createObjectURL(blob);
  p.signal.addEventListener('abort',()=>URL.revokeObjectURL(url),{once:true});return url;
 }
 function zoomControls(p,draw){
  const {button,tools}=p,label=el('span','pv-scale');
  let zoom=1,rotation=0;
  function update(factor=1,turn=0){
   if(!factor){zoom=1;rotation=0}
   else{zoom=Math.min(5,Math.max(.25,zoom*factor));rotation=(rotation+turn)%360}
   minus.disabled=zoom<=.25;plus.disabled=zoom>=5;
   label.textContent=Math.round(zoom*100)+'%';draw(zoom,rotation);
  }
  const minus=button('缩小',()=>update(.8),'minus'),plus=button('放大',()=>update(1.25),'plus');
  tools.append(minus,label,plus,button('适应窗口',()=>update(0),'fit'),button('顺时针旋转',()=>update(1,90),'rotate'));
  return update;
 }
 async function picture(p){
  const {ext,body,read,signal,size}=p;small(p,32);
  const data=await read(0,size);
  const img=el('img','pv-image');
  img.alt=p.file.name;img.draggable=false;
  // SVG is decoded only in image mode. Never insert an untrusted SVG tree into the UI.
  img.src=objectURL(p,DriveRaster.supports(ext)?await DriveRaster.decode(ext,data):new Blob([data],{type:'image/'+images[ext]}));
  try{await img.decode()}catch{throw Error('无法解码这张图片，请确认文件完整且系统支持这种格式。')}
  signal.throwIfAborted();
  const shell=el('div','pv-image-shell');
  body.classList.add('pv-center','pv-photo');shell.append(img);body.append(shell);
  const w=img.naturalWidth||300,h=img.naturalHeight||150;
  const resize=zoomControls(p,(factor,rotation)=>{
   const [x,y]=rotation%180?[h,w]:[w,h];
   const scale=Math.min((body.clientWidth-32)/x,(body.clientHeight-32)/y,1)*factor;
   shell.style.width=x*scale+'px';shell.style.height=y*scale+'px';
   img.style.width=w*scale+'px';img.style.height=h*scale+'px';
   img.style.transform='translate(-50%,-50%) rotate('+rotation+'deg)';
  });
  const observer=new ResizeObserver(()=>resize());observer.observe(body);
  signal.addEventListener('abort',()=>observer.disconnect(),{once:true});
  resize();return w+' × '+h+' px'+(ext==='psd'?' · 合成图':ext.startsWith('tif')?' · 首张图片':'');
 }
 function media(p,isAudio){
  const {body,signal,warn,info,url}=p,player=el(isAudio?'audio':'video');
  body.classList.add('pv-center',isAudio?'pv-audio':'pv-video');
  player.controls=true;player.preload='metadata';player.playsInline=true;
  player.controlsList='nodownload noremoteplayback';
  player.disablePictureInPicture=true;player.disableRemotePlayback=true;
  if(isAudio){
   const card=el('div','pv-album');card.append(p.glyph('note'),el('strong','cut',p.file.name),player);
   body.append(card);
  }else body.append(player);
  signal.addEventListener('abort',()=>{
   player.onerror=null;player.pause();player.removeAttribute('src');player.load();
  },{once:true});
  player.onerror=()=>warn('无法播放。请检查网络，或下载后使用支持该编码的播放器。');
  player.onloadedmetadata=()=>info((player.videoWidth?player.videoWidth+' × '+player.videoHeight+'  ·  ':'')+'按需读取 · 可拖动进度条');
  player.src=url;
  return '按需读取 · 可拖动进度条';
 }
 async function pdf(p){
  const {size,body,read,signal,button,tools,warn}=p;
  if(size>512*MiB)throw Error('PDF 超过 512 MiB，请下载后打开。');
  const [lib,{default:maps}]=await Promise.all([import('./pdf.js'),import('./pdfmaps.js')]);
  lib.GlobalWorkerOptions.workerSrc='./pdf.worker.js';
  class LocalData{
   async fetch({kind,filename}){
    if(!['cMapUrl','standardFontDataUrl'].includes(kind)||!Object.hasOwn(maps,filename))throw Error('字体资源不可用');
    return Uint8Array.from(atob(maps[filename]),ch=>ch.charCodeAt(0));
   }
  }
  const chunk=256*1024,first=await read(0,Math.min(size,chunk));
  signal.throwIfAborted();
  class RangeReader extends lib.PDFDataRangeTransport{
   requestDataRange(start,end){
    read(start,end-start).then(data=>{if(!signal.aborted)this.onDataRange(start,data)})
     .catch(()=>{if(!signal.aborted)warn('PDF 分段读取失败，请重新打开。')});
   }
  }
  const mode=first.length===size?{data:first}:{range:new RangeReader(size,first,true),length:size,rangeChunkSize:chunk,disableStream:true,disableAutoFetch:true};
  const task=lib.getDocument({...mode,BinaryDataFactory:LocalData,useWorkerFetch:false,useWasm:false,
   maxImageSize:32*MiB,isEvalSupported:false,enableXfa:false,canvasMaxAreaInBytes:64*MiB});
  let rendering,revision=0,activePage;
  signal.addEventListener('abort',()=>{revision++;rendering?.cancel();task.destroy().catch(()=>{})},{once:true});
  let doc;
  try{doc=await task.promise}catch(err){throw Error(err.name==='PasswordException'?'这份 PDF 已加密，请下载后打开。':'PDF 解析失败，请确认文件完整或更新 WebView2。')}
  signal.throwIfAborted();
  body.classList.add('pv-pdf');
  const pageNumber=el('input','pv-page'),count=el('span','pv-count','/ '+doc.numPages);
  pageNumber.inputMode='numeric';pageNumber.setAttribute('aria-label','页码');
  let index=1;
  const left=button('上一页',()=>change(-1),'left'),right=button('下一页',()=>change(1),'right');
  tools.append(left,pageNumber,count,right,el('i','pv-sep'));
  pageNumber.onchange=()=>{
   if(/^[0-9]+$/.test(pageNumber.value))change(Number(pageNumber.value)-index);
   pageNumber.value=index;
  };
  pageNumber.onkeydown=e=>{if(e.key==='Enter')pageNumber.blur()};
  function change(step){
   index=Math.min(doc.numPages,Math.max(1,index+step));
   pageNumber.value=index;left.disabled=index===1;right.disabled=index===doc.numPages;
   body.scrollTop=0;refresh();
  }
  p.arrows=change;
  async function draw(factor,rotation){
   const stamp=++revision;
   rendering?.cancel();
   try{
    const page=await doc.getPage(index);if(stamp!==revision)return;
    if(activePage!==page)activePage?.cleanup();
    activePage=page;
    const angle=(rotation+page.rotate)%360;
    const base=page.getViewport({scale:1,rotation:angle});
    const width=Math.min(5000,Math.max(1,(body.clientWidth-42)*factor));
    const ratio=Math.min(devicePixelRatio||1,2,Math.sqrt(14e6/(width*width*base.height/base.width)),8000*base.width/(width*base.height));
    const viewport=page.getViewport({scale:width*ratio/base.width,rotation:angle});
    const canvas=el('canvas');
    canvas.width=Math.ceil(viewport.width);canvas.height=Math.ceil(viewport.height);
    canvas.style.width=width+'px';
    rendering=page.render({canvasContext:canvas.getContext('2d'),viewport});
    await rendering.promise;
    if(stamp===revision)body.replaceChildren(canvas);
   }catch{if(stamp===revision)warn('这一页无法显示，请重试或下载后打开。')}
  }
  const refresh=zoomControls(p,draw);
  change(0);
  let timer;
  const observer=new ResizeObserver(()=>{clearTimeout(timer);timer=setTimeout(()=>refresh(),150)});
  observer.observe(body);
  signal.addEventListener('abort',()=>{clearTimeout(timer);observer.disconnect()},{once:true});
  return 'PDF · 使用 ← → 翻页';
 }
 async function font(p){
  small(p,16);
  const data=await p.read(0,p.size);
  const face=new FontFace('DrivePreviewFont',data);
  try{await face.load()}catch{throw Error('无法解码此字体。')}
  p.signal.throwIfAborted();document.fonts.add(face);
  p.signal.addEventListener('abort',()=>document.fonts.delete(face),{once:true});
  const sample=el('div','pv-type');
  sample.contentEditable='plaintext-only';sample.spellcheck=false;
  sample.textContent='云端漫游，见字如面。\nThe quick brown fox jumps over the lazy dog.\n0123456789  &  ! ?';
  p.body.append(sample);
  const range=el('input');range.type='range';range.min=16;range.max=106;range.value=44;
  range.setAttribute('aria-label','字号');
  range.oninput=()=>sample.style.fontSize=range.value+'px';
  p.tools.append(range);
  return '可编辑示例文字 · 缺字将使用系统字体';
 }
 function parseRows(s,sep,table){
  let quoted=false,value='',tr=el('tr'),limited=false,n=0;
  const add=()=>{
   tr.append(el(n?'td':'th','',value.slice(0,2048)));if(value.length>2048)limited=true;
   value='';
  };
  for(let i=0;i<=s.length;i++){
   const c=s[i];
   if(c==='"'&&(quoted||!value)){
    if(quoted&&s[i+1]==='"'){i++;value+='"'}else quoted=!quoted;
   }else if(i===s.length||(!quoted&&(c==='\r'||c==='\n'||c===sep))){
    if(tr.children.length<80)add();else{limited=true;value=''}
    if(c!==sep){
     if(c==='\r'&&s[i+1]==='\n')i++;
     if(i<s.length||tr.children.length>1||tr.textContent)table.append(tr);
     tr=el('tr');if(++n>=300){limited=i<s.length||limited;break}
    }
   }else value+=c;
  }
  return limited;
 }
 function detect(data){
  if(data[0]===255&&data[1]===254)return 'utf-16le';
  if(data[0]===254&&data[1]===255)return 'utf-16be';
  const sample=data.subarray(0,4096);
  let even=0,odd=0;
  for(let i=0;i<sample.length;i++)if(!sample[i])i%2?odd++:even++;
  if(odd>sample.length*.25&&!even)return 'utf-16le';
  if(even>sample.length*.25&&!odd)return 'utf-16be';
  try{new TextDecoder('utf-8',{fatal:true}).decode(data,{stream:true});return 'utf-8'}catch{return 'gb18030'}
 }
 function printable(data,encoding){
  if(encoding.startsWith('utf-16'))return true;
  if(data[0]===77&&data[1]===90||data[0]===0x7f&&data[1]===69)return false;
  let controls=0;
  for(const x of data.subarray(0,8192)){
   if(x===0)return false;
   if(x<8||x>13&&x<32)controls++;
  }
  return controls<Math.max(3,Math.min(data.length,8192)*.025);
 }
 function markdown(s,root){
  let code=null,lines=s.split(/\r?\n/,6001);
  for(const row of lines.slice(0,6000)){
   if(row.startsWith('~~~')||row.startsWith('\x60\x60\x60')){
    if(code)code=null;else{code=el('pre');root.append(code)}
    continue;
   }
   if(code){code.append(row+'\n');continue}
   const h=/^(#{1,6})\s+(.+)$/.exec(row);
   if(h)root.append(el('h'+Math.min(4,h[1].length),'',h[2]));
   else if(/^> /.test(row))root.append(el('blockquote','',row.slice(2)));
   else if(row.trim())root.append(el('p','',row.replace(/^\s*[-*+] /,'• ')));
  }
  return lines.length>6000;
 }
 async function text(p,prefix){
  const {read,size,ext,body,tools,button,info}=p;
  const head=prefix||await read(0,Math.min(size,64*1024));
  let encoding=detect(head);
  if(!printable(head,encoding)){
   const grid=el('pre','pv-text pv-code');
   const lines=[];for(let i=0;i<Math.min(head.length,2048);i+=16){
    const part=head.subarray(i,i+16);
    lines.push(i.toString(16).padStart(8,'0')+'   '+[...part].map(x=>x.toString(16).padStart(2,'0')).join(' ').padEnd(48)+'  '+[...part].map(x=>x>=32&&x<127?String.fromCharCode(x):'.').join(''));
   }
   grid.textContent=lines.join('\n');body.append(grid);
   return '二进制文件 · 仅显示前 '+bytes(Math.min(head.length,2048))+' 的十六进制数据';
  }
  const n=Math.min(size,2*MiB),data=new Uint8Array(n);data.set(head);
  if(head.length<n)data.set(await read(head.length,n-head.length),head.length);
  const selector=el('select','pv-encoding');selector.setAttribute('aria-label','文字编码');
  for(const value of ['utf-8','gb18030','big5','utf-16le','utf-16be','shift_jis','windows-1252'])selector.add(new Option(value.toUpperCase(),value));
  selector.value=encoding;selector.onchange=()=>{encoding=selector.value;draw()};tools.append(selector);
  const md=['md','markdown','mdown'].includes(ext),csv=['csv','tsv','tab'].includes(ext);
  let formatted=md||csv||ext==='json',wrap=true;
  const toggle=button('切换原文',()=>{formatted=!formatted;draw()},null,'查看原文');
  const wrapping=button('切换换行',()=>{wrap=!wrap;draw()},null,'取消换行');
  if(formatted)tools.append(toggle);tools.append(wrapping);
  function draw(){
   let s=new TextDecoder(encoding).decode(data,{stream:n<size}),note=encoding.toUpperCase(),limited=false;
   if(ext==='json'&&formatted){
    try{
     const value=JSON.parse(s);
     // Bound indentation expansion before pretty-printing deeply nested input.
     let depth=0,budget=0;const visit=[{value,depth}];
     while(visit.length){
      const stage=visit.pop();budget+=stage.depth*2+4;
      if(stage.depth>60||budget>2*MiB)throw new Error();
      if(stage.value&&typeof stage.value==='object'){
       for(const k of Object.keys(stage.value)){
        if(visit.length>=40000)throw new Error();
        visit.push({value:stage.value[k],depth:stage.depth+1});
       }
      }
     }
     s=JSON.stringify(value,null,2);
    }catch{formatted=false;note+=' · 显示原文'}
   }
   toggle.textContent=formatted?'查看原文':'格式化';
   wrapping.hidden=formatted&&(md||csv);wrapping.textContent=wrap?'取消换行':'自动换行';
   if(csv&&formatted){
    const table=el('table','pv-table');limited=parseRows(s,ext==='csv'?',':'\t',table);
    body.replaceChildren(table);
   }else if(md&&formatted){
    const article=el('div','pv-article');limited=markdown(s,article);body.replaceChildren(article);
    note+=' · 简易排版';
   }else{
    const pre=el('pre','pv-text'+(['txt','md','markdown','text'].includes(ext)?'':' pv-code'),s);
    if(!wrap)pre.style.whiteSpace='pre';body.replaceChildren(pre);
   }
   info(note+(n<size?' · 仅读取前 2 MiB':'')+(limited?' · 内容过长，已截取':''));
  }
  draw();
 }
 async function render(p){
  const {ext}=p;
  if(ext==='pdf')return pdf(p);
  if(DriveRaster.supports(ext)||Object.hasOwn(images,ext))return picture(p);
  if(ext==='ts'){
   const head=await p.read(0,Math.min(p.size,64*1024));
   if(printable(head,detect(head)))return text(p,head);
  }
  if(video.includes(ext)||audio.includes(ext))return media(p,audio.includes(ext));
  if(fonts.includes(ext))return font(p);
  return text(p);
 }
 return {supports:()=>true,render};
})();

// Bounded preview of a flattened PSD, TGA raster, or first TIFF directory.
window.DriveRaster=(()=>{
 const MiB=1024*1024, bad='图片数据不完整，或使用了暂不支持的编码。';
 const check=(ok,message=bad)=>{if(!ok)throw new Error(message);};
 const view=b=>new DataView(b.buffer,b.byteOffset,b.byteLength);
 function image(w,h){
  check(w>0&&h>0&&w<=16384&&h<=16384&&w*h<=12000000,'图片预览最多支持 1200 万像素，长边不超过 16384 像素。');
  return new ImageData(w,h);
 }
 // TIFF PackBits and Photoshop RLE encode the same runs. Both source and output are bounded.
 function unpack(src,out){
  let p=0,q=0;
  while(p<src.length){
   const c=src[p++];
   if(c===128)continue;
   const n=c<128?c+1:257-c;
   check(q+n<=out.length);
   if(c<128){
    check(p+n<=src.length);
    out.set(src.subarray(p,p+n),q);p+=n;
   }else{
    check(p<src.length);
    out.fill(src[p++],q,q+n);
   }
   q+=n;
  }
  check(q===out.length);
  return out;
 }
 function psd(b){
  const d=view(b);
  check(d.getUint32(0)===0x38425053&&d.getUint16(4)===1);
  const channels=d.getUint16(12),h=d.getUint32(14),w=d.getUint32(18),mode=d.getUint16(24);
  const colors=mode===3?3:1;
  check((mode===3||mode===1)&&d.getUint16(22)===8&&channels>=colors&&channels<=16,'仅支持 8 位 RGB 或灰度 PSD 合成图。');
  let p=26,alpha=false;
  for(let i=0;i<3;i++){
   const length=d.getUint32(p);p+=4;
   check(p+length<=b.length);
   if(i===2&&length>=6&&d.getUint32(p)>=2&&d.getInt16(p+4)<0)alpha=channels>colors;
   p+=length;
  }
  const compression=d.getUint16(p);p+=2;
  check(compression<2,'仅支持未压缩或 RLE 压缩的 PSD 合成图。');
  const result=image(w,h), target=result.data;
  let sizes=p;
  if(compression===1)p+=2*channels*h;
  const line=new Uint8Array(w);
  for(let c=0;c<colors+(alpha?1:0);c++)for(let y=0;y<h;y++){
   const n=compression?d.getUint16(sizes):w;
   sizes+=2;
   check(p+n<=b.length);
   const raw=b.subarray(p,p+n);p+=n;
   const row=compression?unpack(raw,line):raw;
   for(let x=0,i=y*w*4;x<w;x++,i+=4){
    if(!c)target[i+3]=255;
    if(c===colors)target[i+3]=row[x];
    else if(colors===1)target[i]=target[i+1]=target[i+2]=row[x];
    else target[i+c]=row[x];
   }
  }
  return result;
 }
 function tga(b){
  const d=view(b),type=b[2],gray=type===3||type===11,depth=b[16],flags=b[17];
  const w=d.getUint16(12,true),h=d.getUint16(14,true),stride=depth/8;
  check(b[1]===0&&!(flags&0xc0)&&(gray?[8,16].includes(depth):[2,10].includes(type)&&[16,24,32].includes(depth)),
    '仅支持灰度或真彩色 TGA，支持 RLE 压缩。');
  const result=image(w,h),target=result.data;
  let p=18+b[0],n=0;
  while(n<w*h){
   check(p<b.length);
   const packet=type>=8?b[p++]:0, count=(packet&127)+1, run=packet>=128;
   check(n+count<=w*h&&p+(run?1:count)*stride<=b.length);
   for(let j=0;j<count;j++,n++){
    const x=n%w,y=Math.floor(n/w);
    const i=((flags&32?y:h-1-y)*w+(flags&16?w-1-x:x))*4;
    target[i+3]=255;
    if(gray){
     target[i]=target[i+1]=target[i+2]=b[p];
     if(depth===16)target[i+3]=b[p+1];
    }else if(depth===16){
     const v=d.getUint16(p,true);
     target[i]=(v>>10&31)*255/31;target[i+1]=(v>>5&31)*255/31;target[i+2]=(v&31)*255/31;
     if(flags&15)target[i+3]=v&0x8000?255:0;
    }else{
     target[i]=b[p+2];target[i+1]=b[p+1];target[i+2]=b[p];
     if(depth===32&&(flags&15))target[i+3]=b[p+3];
    }
    if(!run)p+=stride;
   }
   if(run)p+=stride;
  }
  return result;
 }
 // TIFF 6.0 LZW uses MSB-first codes with early width increases.
 function lzw(src,length){
  const dst=new Uint8Array(length),parent=new Uint16Array(4096),suffix=new Uint8Array(4096);
  const stack=new Uint8Array(4096);
  let next=258,width=9,bits=0,buf=0,p=0,q=0,last=-1,first=0;
  while(q<length){
   while(bits<width){check(p<src.length);buf=(buf<<8)|src[p++];bits+=8;}
   bits-=width;
   const code=(buf>>>bits)&((1<<width)-1);
   if(code===256){next=258;width=9;last=-1;continue;}
   check(code!==257&&code<=next);
   let value=code,n=0;
   if(code===next){check(last>=0);stack[n++]=first;value=last;}
   while(value>=258){
    check(value<next&&n<4095);
    stack[n++]=suffix[value];value=parent[value];
   }
   check(value<256&&q+n<length);
   first=value;dst[q++]=first;
   while(n)dst[q++]=stack[--n];
   if(last>=0&&next<4096){
    parent[next]=last;suffix[next++]=first;
    if(width<12&&next===(1<<width)-1)width++;
   }
   last=code;
  }
  return dst;
 }
 async function inflate(src,length){
  const out=new Uint8Array(length);
  const reader=new Blob([src]).stream().pipeThrough(new DecompressionStream('deflate')).getReader();
  let used=0;
  try{
   while(true){
    const {done,value}=await reader.read();
    if(done)break;
    check(used+value.length<=length);
    out.set(value,used);used+=value.length;
   }
   check(used===length);return out;
  }catch{await reader.cancel().catch(()=>{});throw new Error('无法解压此 TIFF 条带。');}
 }
 async function tiff(b){
  const d=view(b),little=b[0]===73;
  const u16=p=>d.getUint16(p,little),u32=p=>d.getUint32(p,little);
  check((little||b[0]===77)&&b[0]===b[1]&&u16(2)===42,'仅支持标准 TIFF 文件。');
  const dir=u32(4),entries=u16(dir),tags=new Map();
  check(entries<=2048&&dir+2+entries*12+4<=b.length);
  for(let i=0,p=dir+2;i<entries;i++,p+=12)tags.set(u16(p),p);
  function values(id,limit,defaults=[]){
   if(!tags.has(id))return defaults;
   const p=tags.get(id),type=u16(p+2),n=u32(p+4),width=type===3?2:type===4?4:1;
   check((type===1||type===3||type===4)&&n>0&&n<=limit);
   const start=n*width>4?u32(p+8):p+8;
   check(start+n*width<=b.length);
   return Array.from({length:n},(_,i)=>width===2?u16(start+2*i):width===4?u32(start+4*i):b[start+i]);
  }
  const one=(id,fallback)=>values(id,1,[fallback])[0];
  const w=one(256),h=one(257),photo=one(262),orientation=one(274,1),samples=one(277,1);
  const bits=values(258,4,[1]),depth=bits[0],compression=one(259,1),predictor=one(317,1);
  const colors=photo===2?3:1,alpha=samples===colors+1;
  check([0,1,2,3].includes(photo)&&orientation>=1&&orientation<=8&&one(284,1)===1&&one(266,1)===1&&
    !tags.has(324)&&values(339,4,[1]).every(n=>n===1)&&(samples===colors||alpha)&&bits.every(n=>n===depth)&&
    (depth===8||depth===16||samples===1&&[1,2,4].includes(depth))&&(photo!==3||samples===1&&depth<=8)&&
    (predictor===1||predictor===2&&depth>=8),'仅支持连续存储的 RGB、调色板或灰度 TIFF 条带。');
  check([1,5,8,32946,32773].includes(compression),'仅支持原始、PackBits、LZW 或 Deflate 压缩的 TIFF。');
  const palette=photo===3?values(320,768):null,levels=1<<depth;
  if(palette)check(palette.length===3*levels);
  const associated=alpha&&one(338,2)===1;
  const rows=one(278,h),stripCount=Math.ceil(h/rows);
  check(rows>0&&stripCount>0&&stripCount<=4096&&(compression!==8&&compression!==32946||stripCount<=1024));
  const offsets=values(273,4096),sizes=values(279,4096);
  check(offsets.length===stripCount&&sizes.length===stripCount&&sizes.reduce((a,v)=>a+v,0)<=b.length);
  const swap=orientation>4,output=swap?image(h,w):image(w,h),dst=output.data;
  const stride=Math.ceil(samples*w*depth/8),mask=levels-1;
  check(stride*h<=48*MiB,'TIFF 解压后体积过大。');
  for(let s=0;s<stripCount;s++){
   const y0=s*rows,lines=Math.min(h-y0,rows),need=lines*stride;
   check(offsets[s]+sizes[s]<=b.length&&sizes[s]>0);
   const raw=b.subarray(offsets[s],offsets[s]+sizes[s]);
   let bytes;
   if(compression===1){check(raw.length===need);bytes=predictor===2?new Uint8Array(raw):raw;}
   else if(compression===32773)bytes=unpack(raw,new Uint8Array(need));
   else if(compression===5)bytes=lzw(raw,need);
   else bytes=await inflate(raw,need);
   const v=view(bytes);
   for(let line=0;line<lines;line++){
    const y=line+y0,base=line*stride;
    if(predictor===2){
     if(depth===8){
      for(let i=base+samples;i<base+stride;i++)bytes[i]+=bytes[i-samples];
     }else{
      for(let i=base+2*samples;i<base+stride;i+=2)v.setUint16(i,v.getUint16(i,little)+v.getUint16(i-2*samples,little),little);
     }
    }
    for(let x=0;x<w;x++){
     const u=orientation===2||orientation===3||orientation===7||orientation===8?w-1-x:x;
     const z=orientation===3||orientation===4||orientation===6||orientation===7?h-1-y:y;
     const pos=(swap?u*h+z:z*w+u)*4;
     const index=x*depth*samples,start=base+(index>>3),step=depth===16?2:1;
     const at=start+(depth===16&&little?1:0);
     const a=alpha?bytes[at+colors*step]:255;
     dst[pos+3]=a;
     if(colors===3){
      dst[pos]=bytes[at];dst[pos+1]=bytes[at+step];dst[pos+2]=bytes[at+2*step];
     }else{
      const gray=depth<8?bytes[start]>>(8-depth-(index&7))&mask:bytes[at];
      if(palette){
       for(let c=0;c<3;c++)dst[pos+c]=palette[c*levels+gray]>>8;
      }else{
       const n=depth<8?gray*255/mask:gray;
       dst[pos]=dst[pos+1]=dst[pos+2]=photo===0?255-n:n;
      }
     }
     if(associated&&a>0&&a<255)for(let c=0;c<3;c++)dst[pos+c]*=255/a;
    }
   }
  }
  return output;
 }
 const types=new Map([['psd',psd],['tga',tga],['tif',tiff],['tiff',tiff]]);
 async function decode(ext,data){
  check(types.has(ext)&&data instanceof Uint8Array&&data.length<=32*MiB);
  try{
   const result=await types.get(ext)(data);
   const canvas=document.createElement('canvas');
   canvas.width=result.width;canvas.height=result.height;
   const ctx=canvas.getContext('2d');check(ctx);
   ctx.putImageData(result,0,0);
   const png=await new Promise(resolve=>canvas.toBlob(resolve,'image/png'));
   canvas.width=canvas.height=0;
   check(png);return png;
  }catch(err){
   if(err instanceof RangeError||err instanceof TypeError)throw new Error(bad);
   throw err;
  }
 }
 return {supports:ext=>types.has(ext),decode};
})();
