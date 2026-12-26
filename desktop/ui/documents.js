'use strict';
// The preview reads only members of this archive. No document HTML, styles,
// scripts, macros, or external relationships are attached to the app DOM.
window.DriveDocs = (() => {
 const kinds = new Map();
 function register(kind, names) {
  for (const ext of names.split(' ')) kinds.set(ext, kind);
 }
 register('word', 'docx docm dotx dotm');
 register('sheet', 'xlsx xlsm xltx xltm');
 register('slides', 'pptx pptm ppsx ppsm potx potm');
 register('odt', 'odt ott');
 register('ods', 'ods ots');
 register('odp', 'odp otp');
 register('epub', 'epub');
 register('comic', 'cbz');
 register('archive', 'zip zipx jar war ear apk aab apks xapk ipa nupkg vsix whl xpi kmz 3mf');
 register('scan', 'tar gz tgz tar.gz rar');
 const MiB = 1024 * 1024, maxPart = 8 * MiB;
 const badFile = '压缩目录或文档结构不完整，可能已加密或格式不匹配。';
 const tooBig = '此文档的内容过大，请下载后打开。';
 const ensure = (ok, message = badFile) => { if (!ok) throw new Error(message); };
 const dataView = bytes => new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
 const u16 = (v, i) => v.getUint16(i, true);
 const u32 = (v, i) => v.getUint32(i, true);
 function u64(v, i) {
  const n = Number(v.getBigUint64(i, true));
  ensure(Number.isSafeInteger(n));
  return n;
 }
 const crcTable = Uint32Array.from({length:256}, (_, n) => {
  for (let i=0; i<8; i++) n = (n >>> 1) ^ (n & 1 ? 0xedb88320 : 0);
  return n;
 });
 function crc(bytes) {
  let n = 0xffffffff;
  for (const b of bytes) n = crcTable[(n ^ b) & 255] ^ (n >>> 8);
  return (n ^ 0xffffffff) >>> 0;
 }
 async function inflate(bytes, length, signal) {
  let filter;
  try { filter = new DecompressionStream('deflate-raw'); }
  catch { throw new Error('此版本 WebView2 无法解压文档，请更新运行时。'); }
  const stream = new Blob([bytes]).stream().pipeThrough(filter).getReader();
  const result = new Uint8Array(length);
  let used = 0;
  try {
   while (true) {
    signal.throwIfAborted();
    const {done,value} = await stream.read();
    if (done) break;
    ensure(used + value.length <= length);
    result.set(value, used);
    used += value.length;
   }
   ensure(used === length);
   return result;
  } catch {
   await stream.cancel().catch(() => {});
   signal.throwIfAborted();
   throw new Error('文档解压失败，数据可能已损坏。');
  }
 }
 // EOCD plus the longest allowed ZIP comment. A small file needs only one request.
 async function archive({size, read, signal}) {
  signal.throwIfAborted();
  ensure(Number.isSafeInteger(size) && size >= 22);
  const start = Math.max(0, size - 65557);
  const tail = await read(start, size - start);
  signal.throwIfAborted();
  ensure(tail.length===size-start);
  const t = dataView(tail);
  async function range(offset, length) {
   signal.throwIfAborted();
   ensure(offset >= 0 && length >= 0 && offset + length <= size);
   const bytes = offset >= start ? tail.subarray(offset-start, offset-start+length) : await read(offset, length);
   signal.throwIfAborted();
   ensure(bytes.length === length);
   return bytes;
  }
  let end = t.byteLength - 22;
  while (end >= 0 && (u32(t,end) !== 0x06054b50 || end + 22 + u16(t,end+20) !== tail.length)) end--;
  ensure(end >= 0);
  ensure(!u32(t,end+4) && u16(t,end+8) === u16(t,end+10), '暂不支持分卷压缩包。');
  let count = u16(t,end+10), length = u32(t,end+12), offset = u32(t,end+16);
  if (count === 0xffff || length === 0xffffffff || offset === 0xffffffff) {
   const loc = dataView(await range(start + end - 20,20));
   ensure(u32(loc,0) === 0x07064b50 && !u32(loc,4) && u32(loc,16) === 1);
   const z = dataView(await range(u64(loc,8),56));
   ensure(u32(z,0) === 0x06064b50 && !u32(z,16) && !u32(z,20) && u64(z,24) === u64(z,32));
   count = u64(z,32); length = u64(z,40); offset = u64(z,48);
  }
  ensure(count <= 20000 && length <= 4 * MiB, '压缩目录过大，最多预览 2 万项、4 MiB 目录。');
  ensure(offset + length <= start + end && (!count || length >= 46));
  const bytes = await range(offset,length), d = dataView(bytes);
  const entries = [], byName = new Map();
  const utf8 = new TextDecoder('utf-8',{fatal:true}), gb = new TextDecoder('gb18030');
  let p = 0;
  for (let i=0; i<count; i++) {
   ensure(p+46 <= length && u32(d,p) === 0x02014b50 && !u16(d,p+34));
   const flags = u16(d,p+8), nameLen = u16(d,p+28), extra = p+46+nameLen;
   const next = extra + u16(d,p+30), after = next + u16(d,p+32);
   ensure(nameLen && nameLen <= 4096 && after <= length);
   const raw = bytes.subarray(p+46, extra);
   let name;
   try { name = utf8.decode(raw); } catch { name = gb.decode(raw); }
   const entry = {name, flags, method:u16(d,p+10), crc:u32(d,p+16), compressed:u32(d,p+20),
                  length:u32(d,p+24), pos:u32(d,p+42)};
   for (let j=extra; j+4<=next; ) {
    const id = u16(d,j), end = j + 4 + u16(d,j+2);
    ensure(end <= next);
    if (id === 1) {
     let k = j+4;
     for (const key of ['length','compressed','pos']) {
      if (entry[key] !== 0xffffffff) continue;
      ensure(k+8<=end);
      entry[key] = u64(d,k);
      k+=8;
     }
    }
    j = end;
   }
   entries.push(entry);
   byName.set(name,entry);
   p = after;
  }
  async function member(name) {
   const e = byName.get(name);
   ensure(e);
   ensure(!(e.flags & 65), '此文件已加密，请下载后解密。');
   ensure(e.method === 0 || e.method === 8, '文档采用了不支持的压缩算法。');
   ensure(e.length <= maxPart && e.compressed <= maxPart + 65536, '单个文档部件超过 8 MiB，请下载后打开。');
   ensure(e.pos + 30 + e.compressed <= offset);
   // Include the usual filename and local extra field in the same range.
   const chunk = await range(e.pos, Math.min(512 + e.compressed, offset-e.pos));
   const h = dataView(chunk);
   ensure(u32(h,0) === 0x04034b50 && u16(h,8) === e.method && !(u16(h,6)&1));
   const skip = 30 + u16(h,26) + u16(h,28);
   ensure(e.pos + skip + e.compressed <= offset);
   let data = skip+e.compressed <= chunk.length ? chunk.subarray(skip,skip+e.compressed) :
              await range(e.pos+skip, e.compressed);
   if (e.method === 8) data = await inflate(data,e.length,signal);
   ensure(data.length === e.length && crc(data) === e.crc, '文档内容校验失败。');
   return data;
  }
  return {entries, byName, member, xml: async name => xml(await member(name))};
 }
 function xml(bytes) {
  const encoding = bytes[0]===0xff && bytes[1]===0xfe ? 'utf-16le' :
                   bytes[0]===0xfe && bytes[1]===0xff ? 'utf-16be' : 'utf-8';
  // EPUB 3 permits a plain HTML doctype. Reject internal subsets, entity
  // declarations, external DTDs and stylesheet processing instructions.
  const source = new TextDecoder(encoding).decode(bytes).replace(/<!DOCTYPE\s+html\s*>/i,'');
  ensure(!/<!DOCTYPE|<!ENTITY|<\?xml-stylesheet/i.test(source),'为安全起见，无法预览含外部声明的文档。');
  let tags = 0, attributes = 0;
  for (let i=0; i<source.length; i++) {
   if (source[i]==='<') ensure(++tags <= 240000, tooBig);
   if (source[i]==='=') ensure(++attributes <= 500000, tooBig);
  }
  const doc = new DOMParser().parseFromString(source,'application/xml');
  ensure(!doc.getElementsByTagName('parsererror').length && !doc.doctype, '文档中的 XML 无法解析。');
  return doc;
 }
 const all = (root, name) => Array.from(root.getElementsByTagNameNS('*',name));
 const first = (root, name) => root.getElementsByTagNameNS('*',name)[0];
 const attr = (node, name) => Array.from(node.attributes).find(a => a.localName===name)?.value || '';
 // Resolve only archive-internal paths, never real filesystem paths or URLs.
 function relative(base, href) {
  if (!href || href.length>4096 || base.length>4096) return '';
  let path;
  try { path = decodeURIComponent((href || '').split(/[?#]/,1)[0]); } catch { return ''; }
  if (!path || /[:\\\0]/.test(path) || path.startsWith('//')) return '';
  const parts = path.startsWith('/') ? [] : base.split('/').slice(0,-1);
  for (const part of path.split('/')) {
   if (part === '..') { if (!parts.length) return ''; parts.pop(); }
   else if (part && part!=='.') parts.push(part);
  }
  return parts.join('/');
 }
 function element(tag, cls, value) {
  const n = document.createElement(tag);
  if (cls) n.className = 'pv-doc-' + cls;
  if (value !== undefined) n.textContent = value;
  return n;
 }
 // Build inert, bounded text views, never copy source elements or attributes.
 function pageView(wide) {
  const root = element('div',wide?'wide':'paper');
  let chars = 0, rows = 0, cells = 0, cut = false;
  function text(value) {
   value = String(value ?? '');
   if (value.length > 32768 || chars + value.length > 750000) {
    value = value.slice(0,Math.max(0, Math.min(32768,750000-chars))) + '…';
    cut = true;
   }
   chars += value.length;
   return value;
  }
  function paragraph(value, heading=false) {
   if (cut || !value.trim()) return;
   if (++rows > 3000) { cut = true; return; }
   root.append(element('div',heading?'heading':'para',text(value.trim())));
  }
  function table() {
   const wrap = element('div','scroll'), grid = element('table','table');
   wrap.append(grid);
   root.append(wrap);
   const body = grid.createTBody();
   return (values,label) => {
    if (cut) return;
    if (++rows > 3000 || cells + values.length > 18000) { cut=true; return; }
    const row = body.insertRow();
    if (label !== undefined) row.append(element('th','index',label));
    for (const v of values.slice(0,100)) {
     row.append(element(label===''?'th':'td','',text(v)));
     cells++;
     if (cut) break;
    }
    if (values.length > 100) cut = true;
   };
  }
  function done() {
   if (cut) root.append(element('div','notice','内容较多，仅显示部分数据。'));
   if (!root.childElementCount) root.append(element('div','notice','此页没有可预览的正文。'));
   return root;
  }
  return {root, paragraph, table, get cut(){return cut;}, done};
 }
 function runs(node, mode) {
  const parts = [];
  function visit(n) {
   if (n.nodeType===3) { if (mode!=='office') parts.push(n.nodeValue); return; }
   if (n.nodeType!==1) return;
   switch(n.localName) {
    case 'del': case 'delText': case 'instrText': case 'rPh': case 'script': case 'style':
    case 'object': case 'iframe': case 'annotation': return;
    case 't': if(mode==='office'){ parts.push(n.textContent); return; } break;
    case 'tab': parts.push('\t'); return;
    case 'br': case 'line-break': parts.push('\n'); return;
    case 's': if(mode==='odf'){ parts.push(' '); return; } break;
    case 'p': if (parts.length) parts.push('\n'); break;
   }
   for(let c=n.firstChild;c;c=c.nextSibling) visit(c);
  }
  visit(node);
  return parts.join('');
 }
 function repeat(n,key) {
  const count = Number(attr(n,key));
  return Number.isSafeInteger(count) && count>0 ? count : 1;
 }
 function simpleTable(table, mode, view, sheet=false) {
  const row = view.table();
  let number = 1;
  for (const tr of all(table, mode==='odf'?'table-row':'tr')) {
   const values = [];
   let width = 0;
   for (const cell of tr.children) {
    if (!['tc','table-cell','covered-table-cell','td','th'].includes(cell.localName)) continue;
    const value = runs(cell,mode).trim() || attr(cell,'value');
    const count = repeat(cell,'number-columns-repeated');
    if (value) {
     for (let i=0;i<count && width+i<100;i++) values[width+i] = value;
     if (width+count>100) values[100] = '';
    }
    width += count;
   }
   const count = repeat(tr,'number-rows-repeated');
   if (values.length) for (let i=0; i<count && !view.cut; i++) row(values, sheet ? number+i : undefined);
   number += count;
   if (view.cut) break;
  }
 }
 function officePage(node, mode, slide=false) {
  const view = pageView(false);
  function visit(n) {
   if (view.cut || !n) return;
   switch(n.localName) {
    case 'notes': case 'del': case 'annotation': case 'script': return;
    case 'tbl': case 'table': simpleTable(n,mode,view); return;
    case 'h': case 'p': {
     const style = first(n,'pStyle');
     const title = n.localName==='h' || (style && /^(heading|title|标题)/i.test(attr(style,'val'))) ||
                   (slide && !view.root.childElementCount);
     view.paragraph(runs(n,mode),title);
     return;
    }
   }
   for (let c=n.firstElementChild;c;c=c.nextElementSibling) visit(c);
  }
  visit(node);
  return view.done();
 }
 function columnName(i) {
  let s = '';
  for (; i>0; i=Math.floor((i-1)/26)) s = String.fromCharCode(65+(i-1)%26) + s;
  return s;
 }
 function excel(doc,strings) {
  const view = pageView(true), data = [], sheet = first(doc,'sheetData');
  ensure(sheet);
  let width=0, index=0, total=0, partial=false;
  for (const tr of sheet.children) {
   if (tr.localName !== 'row') continue;
   index = Number(attr(tr,'r')) || index+1;
   const values = [];
   let next = 0;
   for (const cell of tr.children) {
    if (cell.localName!=='c') continue;
    const ref = /^[A-Z]{1,3}/.exec(attr(cell,'r'));
    const col = ref ? Array.from(ref[0]).reduce((v,c)=>v*26+c.charCodeAt(0)-64,0)-1 : next;
    next = col+1;
    const type = attr(cell,'t');
    let v = first(cell,'v')?.textContent || '';
    if (type === 's' && v!=='') v = strings[Number(v)] ?? '';
    else if (type==='inlineStr') v = runs(cell,'office');
    else if (type==='b' && v!=='') v = v==='1'?'TRUE':'FALSE';
    else if (!v && first(cell,'f')) v = '=' + first(cell,'f').textContent;
    if (v==='') continue;
    if (col>=100) { partial=true; continue; }
    values[col] = v;
   }
   if (!values.length) continue;
   if ((total+=values.length)>18000 || data.length >= 2999) { partial=true; break; }
   width = Math.max(width,values.length);
   data.push([values,String(index)]);
  }
  if (data.length) {
   const row=view.table();
   row(Array.from({length:width},(_,i)=>columnName(i+1)),'');
   for(const [values,label] of data) {
    values.length=width;
    row(values,label);
    if (view.cut) break;
   }
  }
  if (partial && !view.cut) view.root.append(element('div','notice','当前工作表只显示部分行列。'));
  return view.done();
 }
 async function officeOrder(zip, slides) {
  const root = slides?'ppt/':'xl/', file=slides?'presentation.xml':'workbook.xml';
  const path = root+file, rels = root+'_rels/'+file+'.rels';
  const test = slides ? /^ppt\/slides\/slide\d+\.xml$/ : /^xl\/worksheets\/sheet\d+\.xml$/;
  if (zip.byName.has(path) && zip.byName.has(rels)) {
   const map = new Map();
   for (const r of all(await zip.xml(rels),'Relationship')) {
    if (attr(r,'TargetMode')==='External') continue;
    map.set(attr(r,'Id'),relative(path,attr(r,'Target')));
   }
   const items = all(await zip.xml(path),slides?'sldId':'sheet');
   const pages = [];
   for(const item of items) {
    const id = Array.from(item.attributes).find(a=>a.localName==='id' && a.prefix)?.value;
    const src=map.get(id);
    if (src && zip.byName.has(src)) pages.push({src,label:attr(item,'name')});
   }
   if (pages.length) return pages;
  }
  return zip.entries.filter(e=>test.test(e.name)).map(e=>e.name)
    .sort((a,b)=>a.localeCompare(b,'en',{numeric:true})).map(src=>({src}));
 }
 const raster = /\.(?:png|jpe?g|gif|webp)$/i;
 // Do not pass SVG, active content, or unbounded pixel sizes to the image viewer.
 function rasterInfo(bytes) {
  ensure(bytes.length >= 24);
  const d=dataView(bytes), be=i=>d.getUint16(i,false);
  if (d.getUint32(0,false)===0x89504e47 && d.getUint32(4,false)===0x0d0a1a0a)
   return ['png',d.getUint32(16,false),d.getUint32(20,false)];
  if (be(0)===0x4749 && bytes[2]===0x46) return ['gif',u16(d,6),u16(d,8)];
  if (be(0)===0xffd8) {
   for (let i=2;i+8<bytes.length && bytes[i]===255;) {
    const marker=bytes[i+1];
    if (marker===255) { i++; continue; }
    if (marker>=0xc0 && marker<=0xcf && ![0xc4,0xc8,0xcc].includes(marker))
     return ['jpeg',be(i+7),be(i+5)];
    if (marker===0xda) break;
    i+=2+be(i+2);
   }
  }
  if (bytes.length>=30 && u32(d,0)===0x46464952 && u32(d,8)===0x50424557) {
   if (u32(d,12)===0x58385056) return ['webp',1+u16(d,24)+bytes[26]*65536,1+u16(d,27)+bytes[29]*65536];
   if (u32(d,12)===0x4c385056) return ['webp',1+(u32(d,21)&16383),1+((u32(d,21)>>>14)&16383)];
   if (u32(d,12)===0x20385056) return ['webp',u16(d,26)&16383,u16(d,28)&16383];
  }
  throw new Error('不支持的插图格式。');
 }
 async function picture(zip, path, budget, signal) {
  const e=zip.byName.get(path);
  ensure(e && raster.test(path) && (budget.bytes -= e.length)>=0,tooBig);
  const bytes=await zip.member(path);
  const [type,w,h]=rasterInfo(bytes);
  ensure(w && h && w<=16384 && h<=16384 && (budget.pixels-=w*h)>=0,tooBig);
  signal.throwIfAborted();
  const img=element('img','image');
  img.alt='插图'; img.draggable=false;
  const link=URL.createObjectURL(new Blob([bytes],{type:'image/'+type}));
  try {
   img.src=link;
   await img.decode();
   signal.throwIfAborted();
   return img;
  } finally { URL.revokeObjectURL(link); }
 }
 async function chapters(zip) {
  const container=await zip.xml('META-INF/container.xml');
  const root=first(container,'rootfile');
  ensure(root);
  const opf=relative('',attr(root,'full-path'));
  const doc=await zip.xml(opf), manifest=new Map();
  for(const item of all(doc,'item')) manifest.set(attr(item,'id'),relative(opf,attr(item,'href')));
  return all(doc,'itemref').map(ref=>({src:manifest.get(attr(ref,'idref'))}))
   .filter(item=>item.src && zip.byName.has(item.src));
 }
 async function epubPage(zip,path,signal) {
  const doc=await zip.xml(path);
  const view=pageView(false), pictures=[];
  const parts=[];
  function flush(heading=false) {
   if (!parts.length) return;
   view.paragraph(parts.join('').replace(/\s+/g,' '),heading);
   parts.length=0;
  }
  function visit(n) {
   if (view.cut || !n) return;
   if (n.nodeType===3) { parts.push(n.nodeValue); return; }
   if (n.nodeType!==1 || ['script','style','iframe','object','audio','video','head','noscript'].includes(n.localName)) return;
   const tag=n.localName.toLowerCase();
   if (tag==='img' || tag==='image') {
    flush();
    const src=relative(path,attr(n,'src') || attr(n,'href'));
    if (!raster.test(src) || !zip.byName.has(src) || pictures.length>=6) {
     view.paragraph(attr(n,'alt'));
     return;
    }
    const slot=element('div','picture',attr(n,'alt') || '插图');
    view.root.append(slot);
    pictures.push({slot,src});
    return;
   }
   if (tag==='table') { flush();simpleTable(n,'book',view); return; }
   const heading=/^h[1-6]$/.test(tag);
   const block=heading || ['p','br','div','section','li','blockquote','pre','figcaption'].includes(tag);
   if (block) flush();
   for(let c=n.firstChild;c;c=c.nextSibling) visit(c);
   if (block) flush(heading);
  }
  visit(first(doc,'body') || doc.documentElement);
  flush();
  const budget={bytes:12*MiB,pixels:24000000};
  for(const {slot,src} of pictures) {
   try { slot.replaceChildren(await picture(zip,src,budget,signal)); }
   catch { signal.throwIfAborted(); }
  }
  return view.done();
 }
 // For non-ZIP formats the headers are interleaved with file data. Cache a
 // small window and seek past payloads. Never issue a request per member.
 const stopScan = Symbol('scan limit');
 const noVolumes = '暂不支持分卷压缩包。';
 const locked = '压缩目录已加密，请下载后解密。';
 const utf = new TextDecoder('utf-8',{fatal:true}), gb = new TextDecoder('gb18030');
 function fileText(bytes) {
  const nul = bytes.indexOf(0);
  if (nul>=0) bytes=bytes.subarray(0,nul);
  try { return utf.decode(bytes); } catch { return gb.decode(bytes); }
 }
 async function scanArchive({ext,size,read,signal,name}) {
  const entries=[];
  let base=0, chunk=new Uint8Array(), requests=0, count=0, caption='';
  ensure(Number.isSafeInteger(size) && size>0);
  async function get(pos,n) {
   signal.throwIfAborted();
   ensure(Number.isSafeInteger(pos) && pos>=0 && n>=0 && pos+n<=size);
   if (n>65536) throw stopScan;
   if (pos<base || pos+n>base+chunk.length) {
    if (++requests>12) throw stopScan;
    const length=Math.min(65536,size-pos);
    chunk=await read(pos,length);
    signal.throwIfAborted();
    ensure(chunk.length===length);
    base=pos;
   }
   return chunk.subarray(pos-base,pos-base+n);
  }
  function step() {
   if (++count>2000) throw stopScan;
  }
  function add(name,length,folder=false,encrypted=false) {
   ensure(name && (length===null || (Number.isSafeInteger(length) && length>=0)));
   if (name.length>4096) throw stopScan;
   name=name.replaceAll('\\','/');
   entries.push({name:folder && !name.endsWith('/') ? name+'/' : name,length,flags:encrypted?1:0});
  }
  try {
   const source={get,step,add,size};
   if (ext==='rar') await rar(source);
   else if (ext==='tar') await tar(source);
   else caption=await gzip(source,ext!=='gz' || /\.tar\.gz$/i.test(name),name,signal);
  } catch (e) {
   if (e!==stopScan) throw e;
   ensure(entries.length,'已达到目录预览上限，未读到文件条目。');
   caption='扫描达到上限 · 仅显示前 '+entries.length+' 项';
  }
  return {entries,caption};
 }
 function octal(bytes) {
  if (bytes[0]===0x80) {
   let size=0;
   for (const b of bytes.subarray(1)) size=size*256+b;
   ensure(Number.isSafeInteger(size));
   return size;
  }
  const str=fileText(bytes).trim();
  ensure(/^[0-7]*$/.test(str));
  return parseInt(str || '0',8);
 }
 function isTar(h) {
  if (h.length!==512) return false;
  const stored=fileText(h.subarray(148,156)).trim();
  if (!/^[0-7]+$/.test(stored)) return false;
  let sum=0, signed=0;
  for (let i=0; i<512; i++) {
   const b=i>=148 && i<156 ? 32 : h[i];
   sum+=b;
   signed+=b>127 ? b-256 : b;
  }
  return [sum,signed].includes(parseInt(stored,8));
 }
 function pax(bytes) {
  const attrs={};
  for (let i=0; i<bytes.length;) {
   const j=bytes.indexOf(32,i);
   ensure(j>i && j-i<10);
   const length=Number(fileText(bytes.subarray(i,j)));
   ensure(Number.isInteger(length) && length>j-i+1 && i+length<=bytes.length && bytes[i+length-1]===10);
   const pair=fileText(bytes.subarray(j+1,i+length-1));
   if (pair.startsWith('path=')) attrs.path=pair.slice(5);
   if (pair.startsWith('size=')) attrs.size=Number(pair.slice(5));
   i+=length;
  }
  return attrs;
 }
 async function tar({get,step,add,size}) {
  let pos=0, attrs={};
  while (pos<size) {
   const h=await get(pos,512);
   ensure(h.length===512);
   if (!h.some(Boolean)) return;
   step();
   ensure(isTar(h),'TAR 目录校验失败。');
   const type=String.fromCharCode(h[156]);
   let length=octal(h.subarray(124,136));
   pos+=512;
   if (type==='x' || type==='L') {
    const raw=await get(pos,length);
    attrs=type==='L' ? {path:fileText(raw)} : pax(raw);
   } else if (!['g','K'].includes(type)) {
    ensure(type!=='S','暂不支持 GNU 稀疏文件目录。');
    const prefix=fileText(h.subarray(257,263))==='ustar' ? fileText(h.subarray(345,500)) : '';
    const name=attrs.path || (prefix ? prefix+'/' : '')+fileText(h.subarray(0,100));
    length=attrs.size ?? length;
    add(name,length,type==='5');
    attrs={};
   }
   pos+=Math.ceil(length/512)*512;
   ensure(Number.isSafeInteger(pos) && pos<=size);
  }
 }
 async function gzip(source,expectTar,name,signal) {
  const {size,get,add}=source;
  const h=await get(0,Math.min(size,65536));
  ensure(h.length>=18 && h[0]===31 && h[1]===139 && h[2]===8 && !(h[3]&224),'GZIP 文件头无效。');
  let at=10, filename='';
  if (h[3]&4) at+=2+u16(dataView(h),10);
  if (h[3]&8) {
   const end=h.indexOf(0,at);
   ensure(end>=at && end-at<=4096);
   filename=fileText(h.subarray(at,end));
  }
  // Decode only as far as the next requested TAR header. Small compressed
  // chunks limit the expansion of any single DecompressionStream write.
  let cursor=0, offset=0, block=new Uint8Array(), stopped=false;
  const input=new ReadableStream({
   async pull(ctrl) {
    if (stopped || cursor===size) { ctrl.close();return; }
    const bytes=await get(cursor,Math.min(2048,size-cursor));
    cursor+=bytes.length;
    ctrl.enqueue(bytes);
   }
  });
  const stream=input.pipeThrough(new DecompressionStream('gzip')).getReader();
  async function unpack(pos,n,short=false) {
   if (pos+n>8*MiB || n>65536) throw stopScan;
   const out=new Uint8Array(n);
   for(let used=0;used<n;) {
    signal.throwIfAborted();
    if (pos+used>=offset+block.length) {
     const {value,done}=await stream.read();
     if (done && short) return out.subarray(0,used);
     ensure(!done);
     offset+=block.length;
     block=value;
     continue;
    }
    const from=pos+used-offset;
    ensure(from>=0);
    const bytes=block.subarray(from,from+n-used);
    out.set(bytes,used);
    used+=bytes.length;
   }
   return out;
  }
  try {
   const first=await unpack(0,512,true);
   if (expectTar || isTar(first)) {
    await tar({...source,get:(p,n)=>p===0 ? first : unpack(p,n),size:Number.MAX_SAFE_INTEGER});
    return '';
   }
   add(filename || name?.replace(/\.gz$/i,'') || '压缩数据',null);
   return 'GZIP · 仅显示首个成员的文件名';
  } catch(e) {
   if (e instanceof TypeError) throw new Error('GZIP 数据损坏或运行时不支持此格式。');
   throw e;
  } finally {
   stopped=true;
   await stream.cancel().catch(()=>{});
  }
 }
 // RAR 4 stores a legacy filename followed by a compact UTF-16 delta.
 function rar4Name(bytes,unicode) {
  const split=bytes.indexOf(0);
  if (!unicode || split<0 || split+1>=bytes.length) return fileText(bytes);
  const high=bytes[split+1]<<8;
  let at=split+2, flags=0,bits=0, name='';
  const take=()=>{ensure(at<bytes.length);return bytes[at++];};
  while (at<bytes.length && name.length<=4096) {
   if (!bits) {flags=take();bits=8;}
   bits-=2;
   switch ((flags>>>bits)&3) {
    case 0:name+=String.fromCharCode(take());break;
    case 1:name+=String.fromCharCode(high|take());break;
    case 2:name+=String.fromCharCode(take()|(take()<<8));break;
    case 3: {
     const n=take(), shift=n&128?take():0;
     for (let j=0; j<(n&127)+2; j++) {
      ensure(name.length<split);
      const b=bytes[name.length];
      name+=String.fromCharCode(n&128 ? high|((b+shift)&255) : b);
     }
     break;
    }
   }
  }
  return name;
 }
 function rar4(h,first,add) {
  const d=dataView(h), type=h[2], flags=u16(d,3);
  ensure((crc(h.subarray(2))&65535)===u16(d,0),'RAR 目录校验失败。');
  ensure(!first || type===0x73);
  if (type===0x73) {
   ensure(!(flags&128),locked);
   ensure(!(flags&1),noVolumes);
  }
  if (type===0x7b) return null;
  ensure(!(flags&0x8000) || h.length>=11);
  let packed=flags&0x8000 ? u32(d,7) : 0;
  if (type===0x74 || type===0x7a) {
   const offset=flags&256 ? 40 : 32;
   ensure(h.length>=offset && !(flags&3),noVolumes);
   let length=u32(d,11);
   packed=u32(d,7);
   if (flags&256) {
    packed+=u32(d,32)*4294967296;
    length+=u32(d,36)*4294967296;
   }
   const end=offset+u16(d,26);
   ensure(end<=h.length);
   if (type===0x74)
    add(rar4Name(h.subarray(offset,end),flags&512),length,(flags&224)===224,flags&4);
  }
  return packed;
 }
 function variable(h,start) {
  let pos=start;
  function number() {
   let value=0;
   for(let i=0;i<10;i++) {
    ensure(pos<h.length);
    const b=h[pos++];
    value+=(b&127)*2**(7*i);
    ensure(Number.isSafeInteger(value));
    if (!(b&128)) return value;
   }
   throw new Error(badFile);
  }
  return {number,get pos(){return pos;}};
 }
 function rar5(h,start,first,add) {
  ensure(crc(h.subarray(4))===u32(dataView(h),0),'RAR 目录校验失败。');
  const reader=variable(h,start), num=reader.number;
  const type=num(), flags=num();
  ensure(type!==4,locked);
  ensure(!first || type===1);
  ensure(!(flags&24),noVolumes);
  const extra=flags&1?num():0, packed=flags&2?num():0;
  ensure(reader.pos+extra<=h.length);
  if (type===1) ensure(!(num()&1),noVolumes);
  if (type===5) return null;
  if (type===2) {
   const fileFlags=num(), length=num();
   num(); // attributes
   const file=variable(h,reader.pos+((fileFlags&2)?4:0)+((fileFlags&4)?4:0));
   file.number(); // compression parameters
   file.number(); // host OS
   const nameLength=file.number(), end=file.pos+nameLength;
   ensure(end<=h.length-extra);
   let encrypted=false;
   for(let pos=h.length-extra;pos<h.length;) {
    const field=variable(h,pos);
    const length=field.number(), next=field.pos+length;
    if (field.number()===1) encrypted=true;
    ensure(next>=field.pos && next<=h.length);
    pos=next;
   }
   add(fileText(h.subarray(file.pos,end)),fileFlags&8?null:length,fileFlags&1,encrypted);
  }
  return packed;
 }
 async function rar({get,step,add,size}) {
  const sig=await get(0,8);
  ensure(u32(dataView(sig),0)===0x21726152 && sig[4]===26 && sig[5]===7 &&
   (sig[6]===0 || (sig[6]===1 && !sig[7])),'暂只支持普通 RAR 4、RAR 5 压缩包。');
  const modern=sig[6]===1;
  let first=true, pos=modern?8:7;
  do {
   step();
   const head=await get(pos,Math.min(14,size-pos));
   ensure(head.length>=7);
   let packed;
   if (modern) {
    const cursor=variable(head,4);
    const length=cursor.number(), n=cursor.pos+length;
    packed=rar5(await get(pos,n),cursor.pos,first,add);
    pos+=n;
   } else {
    const n=u16(dataView(head),5);
    ensure(n>=7);
    packed=rar4(await get(pos,n),first,add);
    pos+=n;
   }
   if (packed===null) return;
   first=false;
   pos+=packed;
   ensure(pos<=size);
  } while(pos<size);
 }
 function byteSize(size) {
  if (size===null) return '大小未知';
  if (!size) return '0 B';
  const unit=Math.min(5,Math.floor(Math.log2(size)/10));
  return Number((size/1024**unit).toFixed(1))+' '+['B','KiB','MiB','GiB','TiB','PiB'][unit];
 }
 function directory(entries,offset) {
  const list=element('div','files');
  if (!entries.length) list.append(element('div','notice','压缩包为空。'));
  for (const e of entries.slice(offset,offset+150)) {
   const row=element('div','file'), folder=e.name.endsWith('/');
   const safe=e.name.replace(/[\u0000-\u001f\u202a-\u202e\u2066-\u2069]/g,'�');
   row.append(element('span','name',safe),element('span','size',folder?'文件夹':((e.flags&1?'加密 · ':'')+byteSize(e.length))));
   list.append(row);
  }
  return list;
 }
 async function render(options) {
  const {ext,body,tools,signal}=options, kind=kinds.get(ext);
  ensure(kind,'暂不支持此文档格式。');
  const zip=kind==='scan' ? await scanArchive(options) : await archive(options);
  let pages, load, label='页', note='提取正文与表格，未还原原始排版';
  switch(kind) {
   case 'word': {
    const doc=await zip.xml('word/document.xml');
    const root=first(doc,'body');
    ensure(root);
    body.replaceChildren(officePage(root,'office'));
    return note;
   }
   case 'sheet': case 'slides': {
    const slides=kind==='slides';
    pages=await officeOrder(zip,slides);
    if (slides) {
     note='按页提取幻灯片文字与表格';
     load=async p=>officePage((await zip.xml(p.src)).documentElement,'office',true);
    } else {
     label='表';
     note='显示单元格原始值，不执行公式或宏';
     const strings=[];
     if (zip.byName.has('xl/sharedStrings.xml')) {
      const sst=(await zip.xml('xl/sharedStrings.xml')).documentElement;
      for (const n of sst.children) if (n.localName==='si') strings.push(runs(n,'office'));
     }
     load=async p=>excel(await zip.xml(p.src),strings);
    }
    break;
   }
   case 'odt': case 'ods': case 'odp': {
    const doc=await zip.xml('content.xml');
    const root=first(doc,'body');
    ensure(root);
    if (kind==='odt') {
     body.replaceChildren(officePage(root,'odf'));
     return note;
    }
    const sheet=kind==='ods';
    label=sheet?'表':'页';
    note=sheet?'显示表格内容，不执行公式或宏':'按页提取幻灯片文字与表格';
    pages=all(root,sheet?'table':'page').map(node=>({node,label:attr(node,'name')}));
    load=p=>{
     if (!sheet) return officePage(p.node,'odf',true);
     const view=pageView(true);
     simpleTable(p.node,'odf',view,true);
     return view.done();
    };
    break;
   }
   case 'epub':
    label='章'; note='按阅读顺序显示正文和部分插图';
    pages=await chapters(zip);
    load=p=>epubPage(zip,p.src,signal);
    break;
   case 'comic': {
    const sort = new Intl.Collator('zh-CN',{numeric:true});
    pages=zip.entries.filter(e=>raster.test(e.name) && !e.name.startsWith('__MACOSX/'))
      .sort((a,b)=>sort.compare(a.name,b.name));
    note='按文件名顺序阅读';
    load=async p=>{
     const box=element('div','comic');
     box.append(await picture(zip,p.name,{bytes:maxPart,pixels:24000000},signal));
     return box;
    };
    break;
   }
   case 'scan': case 'archive':
    pages=Array.from({length:Math.max(1,Math.ceil(zip.entries.length/150))},(_,i)=>({offset:i*150}));
    note=zip.caption || '压缩包目录 · '+zip.entries.length.toLocaleString('zh-CN')+' 项';
    load=p=>directory(zip.entries,p.offset);
    break;
  }
  ensure(pages.length,'没有找到可预览的内容。');
  ensure(pages.length<=5000,'页数过多，请下载后打开。');
  signal.throwIfAborted();
  const previous=element('button','step','上一'+label), next=element('button','step','下一'+label);
  const select=element('select','picker');
  select.setAttribute('aria-label','选择'+(label==='表'?'工作表':label==='章'?'章节':'页码'));
  previous.type=next.type='button';
  for (let i=0;i<pages.length;i++) {
   const suffix=pages[i].label?' · '+pages[i].label.slice(0,64):'';
   select.append(element('option','', (i+1)+' / '+pages.length+suffix));
  }
  let index=0;
  async function show(i) {
   if (signal.aborted || i<0 || i>=pages.length) return;
   index=i;
   previous.disabled=next.disabled=select.disabled=true;
   select.selectedIndex=i;
   if (body.childElementCount) body.replaceChildren(element('div','notice','正在读取…'));
   try {
    const page=await load(pages[i]);
    signal.throwIfAborted();
    body.replaceChildren(page);
    body.scrollTo(0,0);
   } catch(err) {
    if (signal.aborted) return;
    if (pages.length===1) throw err;
    body.replaceChildren(element('div','notice',err.message || '此页无法读取，请尝试下一页。'));
   } finally {
    select.disabled=false;
    previous.disabled=i===0;
    next.disabled=i===pages.length-1;
   }
  }
  previous.onclick=()=>show(index-1);
  next.onclick=()=>show(index+1);
  select.onchange=()=>show(select.selectedIndex);
  if (pages.length>1) tools.replaceChildren(previous,select,next);
  await show(0);
  return note;
 }
 return {supports:ext=>kinds.has(ext), render};
})();
