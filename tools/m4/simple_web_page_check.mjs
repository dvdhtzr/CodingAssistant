// Checks the files of a simple web project as text, before any browser opens them. Nothing runs here.
// This finds mistakes, such as a missing file. It is not what keeps the computer safe: the container is.
import path from 'node:path/posix';

const RAW=new Set(['script','style','title','textarea']);
const MAX_PROBLEMS=20;
const scheme=/^[a-z][a-z0-9+.-]*:/i;

// The file a reference points to: null for the same page, undefined for something outside the project.
function localFile(owner,reference){
  const value=reference.trim();
  if(value.startsWith('//')||value.includes('\\')||scheme.test(value))return undefined;
  const clean=value.split(/[?#]/,1)[0];
  if(clean==='')return null;
  let decoded;try{decoded=decodeURIComponent(clean);}catch{return undefined;}
  const full=path.normalize(decoded.startsWith('/')?decoded.slice(1):path.join(path.dirname(owner),decoded));
  if(full.startsWith('..'))return undefined;
  return full==='.'||full===''?'index.html':full.endsWith('/')?full+'index.html':full;
}
// Reads tags the way a browser would for ordinary pages. Text inside scripts and styles is not markup.
export function readTags(html){
  const tags=[];
  let i=0;
  while((i=html.indexOf('<',i))>=0){
    if(html.startsWith('<!--',i)){
      const end=html.indexOf('-->',i+4);if(end<0)break;
      i=end+3;continue;
    }
    const open=/^<([a-z][a-z0-9-]*)/i.exec(html.slice(i,i+80));
    if(!open){i++;continue;}
    const tag=open[1].toLowerCase(),attributes=Object.create(null);
    const attribute=/[\s/]*(?:(>)|([^\s=>/]+)(?:\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s>"']+)))?)/y;
    attribute.lastIndex=i+open[0].length;
    let closed=false;
    for(;;){
      const at=attribute.lastIndex,match=attribute.exec(html);
      if(!match){
        // Skip a stray character, as a browser does. A tag that never ends is not shown at all.
        if(at>=html.length)break;
        attribute.lastIndex=at+1;continue;
      }
      if(match[1]){closed=true;break;}
      attributes[match[2].toLowerCase()]??=match[3]??match[4]??match[5]??'';
    }
    if(!closed)break;
    i=attribute.lastIndex;
    let text='';
    if(RAW.has(tag)){
      const end=new RegExp('</'+tag+'[\\s>]','i').exec(html.slice(i));
      text=html.slice(i,end?i+end.index:html.length);i+=text.length;
    }
    tags.push({tag,attributes,text});
  }
  return tags;
}
const words=value=>(value??'').toLowerCase().split(/\s+/);
const unescape=value=>value.replace(/&amp;/gi,'&');

// checkSyntax(text,'script'|'module') says whether JavaScript can be read. It must never run it.
export function inspectSimpleWebFiles(files,checkSyntax){
  const contents=new Map(files.map(f=>[f.path,f.content])),problems=[],modules=new Set(),classic=new Set(),scripts=new Map();
  const report=(code,file,reference='')=>{
    if(problems.length<MAX_PROBLEMS)problems.push(Object.freeze({code,file,reference:reference.replace(/[^\x20-\x7e]/g,'?').slice(0,140)}));
  };
  const need=(owner,reference)=>{
    const file=localFile(owner,unescape(reference));
    if(file===undefined)report('OUTSIDE_RESOURCE',owner,reference);
    else if(file!==null&&!contents.has(file))report('FILE_MISSING',owner,reference);
    else return file;
    return null;
  };
  const style=(owner,css)=>{
    const text=css.replace(/\/\*[\s\S]*?\*\//g,'');
    for(const m of text.matchAll(/url\(\s*(?:"([^"]*)"|'([^']*)'|([^)"'\s]*))\s*\)|@import\s+(?:"([^"]*)"|'([^']*)')/gi)){
      const reference=m[1]??m[2]??m[3]??m[4]??m[5]??'';
      if(!/^(?:data:|#)/i.test(reference.trim()))need(owner,reference);
    }
  };
  const imports=(owner,text)=>{
    for(const m of text.matchAll(/(?:\bfrom|\bimport)\s*\(?\s*["'](\.{0,2}\/[^"'\n]+)["']/g)){
      const target=need(owner,m[1]);if(target?.endsWith('.js'))modules.add(target);
    }
  };
  if(!contents.has('index.html'))report('FIRST_PAGE_MISSING','index.html');
  for(const [file,content] of contents){
    if(file.endsWith('.css'))style(file,content);
    else if(file.endsWith('.json')){try{JSON.parse(content);}catch{report('JSON_INVALID',file);}}
    else if(file.endsWith('.html')){
      for(const {tag,attributes,text} of readTags(content)){
        if(attributes.style)style(file,unescape(attributes.style));
        if(tag==='style')style(file,text);
        else if(tag==='base')report('BASE_TAG_NOT_SUPPORTED',file,attributes.href??'');
        else if(tag==='script'){
          const type=(attributes.type??'').trim().toLowerCase();
          if(type!==''&&type!=='module'&&!/^(?:text|application)\/(?:java|ecma)script$/.test(type))continue;
          if(typeof attributes.src==='string'){
            const target=need(file,attributes.src);
            if(target)(type==='module'?modules:classic).add(target);
          }else if(text.trim()){
            if(type==='module')imports(file,text);
            scripts.set(file+' (script '+(scripts.size+1)+')',{file,text,kinds:[type==='module'?'module':'script']});
          }
        }else if(tag==='link'){
          if(words(attributes.rel).some(x=>['stylesheet','icon','modulepreload','preload'].includes(x))&&
            !/^data:/i.test(attributes.href??''))need(file,attributes.href??'');
        }else if(['img','audio','video','source','iframe','embed','track'].includes(tag)){
          if(attributes.src&&!/^data:/i.test(attributes.src))need(file,attributes.src);
        }else if(tag==='a'&&attributes.href&&!scheme.test(attributes.href)&&!attributes.href.startsWith('//'))
          need(file,attributes.href);
      }
    }
  }
  // Files that a module imports are modules too.
  for(const file of modules)imports(file,contents.get(file)??'');
  for(const [file,content] of contents)
    if(file.endsWith('.js'))scripts.set(file,{file,text:content,
      kinds:modules.has(file)?['module']:classic.has(file)?['script']:['script','module']});
  for(const {file,text,kinds} of scripts.values())
    if(!kinds.some(kind=>checkSyntax(text,kind)===true))report('JAVASCRIPT_INVALID',file);
  return Object.freeze(problems);
}
