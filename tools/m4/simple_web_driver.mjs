// Uses a page the way a person does: real mouse and key events, and only text that can be seen.
// It reads the page from a separate JavaScript world, so a page that replaces the browser's own
// functions cannot change what is read. Text from a test list is passed as data, never as code.
import fs from 'node:fs';
import path from 'node:path';
import {spawn} from 'node:child_process';
import {QUALIFICATION_BROWSER_ARGS,createPipeTransport,closeBrowserProcess} from './windows_aet8_pipe_driver.mjs';
import {createCandidateSessionManager} from './static_web_candidate_driver.mjs';
import {isCheck} from './simple_web_test_list.mjs';

const sleep=ms=>new Promise(resolve=>setTimeout(resolve,ms));
const fail=code=>{throw Error(code);};
export const FAILURES=Object.freeze(['TEXT_NOT_FOUND','TEXT_STILL_THERE','FIELD_VALUE_DIFFERENT','LABEL_NOT_FOUND',
  'FIELD_NOT_FOUND','FIELD_NOT_UNIQUE','FIELD_NOT_EDITABLE','OPTION_NOT_FOUND','BUTTON_NOT_FOUND','BUTTON_NOT_UNIQUE',
  'BUTTON_DISABLED','CONTROL_COVERED','CONTROL_DID_NOT_CHANGE','PAGE_NOT_FOUND','PAGE_LEFT_PROJECT','PAGE_STOPPED_RESPONDING']);
export const SEEN_LIMIT=240;
// The project did something wrong. Every other error means that the check itself could not be done.
export class PageFailure extends Error{
  constructor(code,seen=''){super(code);this.seen=printable(seen);}
}
const clean=text=>text.replace(/[\p{C}\u2028\u2029]/gu,' ').replace(/\s+/g,' ').trim();
export const printable=text=>clean(clean(String(text)).slice(0,SEEN_LIMIT));

// Runs inside the page's separate world. It is sent as source text, so it may use nothing from this file.
function pageTools(){
  const tidy=text=>text.replace(/\s+/g,' ').trim();
  const key=text=>tidy(text).replace(/[\s:*]+$/,'').toLowerCase();
  const short=text=>key(text).replace(/\s*\([^()]*\)$/,'');
  const shown=e=>{
    if(!e.checkVisibility({opacityProperty:true,visibilityProperty:true}))return false;
    const style=getComputedStyle(e);
    if(parseFloat(style.fontSize)<4)return false;
    const range=document.createRange();range.selectNodeContents(e);
    const r=style.display==='contents'?range.getBoundingClientRect():e.getBoundingClientRect();
    return r.width>=2&&r.height>=2&&r.right+scrollX>0&&r.bottom+scrollY>0;
  };
  const has=(text,wanted)=>{
    wanted=tidy(wanted);
    const word=/[\p{L}\p{N}]/u,escaped=wanted.replace(/[.*+?^${}()|[\]\\\/]/g,'\\$&');
    const before=word.test(wanted[0])?'(?<![\\p{L}\\p{N}]|\\p{N}[.,])'+(/\p{N}/u.test(wanted[0])?'(?<![-\u2212][$\u20ac\u00a3]?)':''):'';
    const after=word.test(wanted.at(-1))?'(?![\\p{L}\\p{N}]|[.,]\\p{N})':'';
    return new RegExp(before+escaped+after,'iu').test(tidy(text));
  };
  const results=()=>[...document.querySelectorAll('input[readonly],input:disabled,textarea[readonly],textarea:disabled')]
    .filter(e=>e.type!=='hidden'&&e.type!=='password'&&shown(e));
  // The smallest visible pieces of the page for which the text test holds.
  const pieces=(root,test)=>{
    const found=[],visit=e=>{
      if(!(e instanceof HTMLElement)||!test(e.innerText))return false;
      let deeper=false;
      for(const child of e.children)if(visit(child))deeper=true;
      if(!deeper&&shown(e))found.push(e);
      return true;
    };
    visit(root);
    return found;
  };
  const contains=(root,wanted)=>pieces(root,text=>has(text,wanted)).length>0||
    results().some(e=>root.contains(e)&&has(e.value,wanted));
  const labelText=label=>{
    let text='';
    const walk=node=>{
      for(const child of node.childNodes)
        if(child.nodeType===3)text+=child.data;
        else if(child.nodeType===1&&!child.matches('input,select,textarea,button,output,script,style')){text+=' ';walk(child);text+=' ';}
    };
    walk(label);return text;
  };
  const names=e=>[...[...(e.labels??[])].map(labelText),e.getAttribute('aria-label'),
    ...(e.getAttribute('aria-labelledby')??'').split(/\s+/).filter(Boolean).map(id=>document.getElementById(id)?.innerText),
    e.getAttribute('placeholder'),e.getAttribute('title')].filter(x=>x&&x.trim());
  const pick=(all,wanted)=>{
    const exact=all.filter(([,n])=>n.some(x=>key(x)===key(wanted)));
    return (exact.length?exact:all.filter(([,n])=>n.some(x=>short(x)===key(wanted)))).map(([e])=>e);
  };
  const field=wanted=>{
    const all=[...document.querySelectorAll('input:not([type=hidden],[type=submit],[type=button],[type=reset],[type=image]),select,textarea,[contenteditable=""],[contenteditable=true]')]
      .filter(e=>shown(e)||[...(e.labels??[])].some(shown)).map(e=>[e,names(e)]);
    const found=pick(all,wanted);
    return found.length===1?{e:found[0]}:{error:found.length?'FIELD_NOT_UNIQUE':'FIELD_NOT_FOUND'};
  };
  const button=wanted=>{
    const all=[...document.querySelectorAll('button,input[type=submit],input[type=button],input[type=reset],a[href],summary,[role=button],[role=link],[role=tab],[role=menuitem]')]
      .filter(shown).map(e=>[e,[e.getAttribute('aria-label')||(e instanceof HTMLInputElement?e.value:e.innerText)||e.title].filter(Boolean)]);
    const found=pick(all,wanted);
    return found.length===1?{e:found[0]}:{error:found.length?'BUTTON_NOT_UNIQUE':'BUTTON_NOT_FOUND'};
  };
  const point=(e,partners=[])=>{
    e.scrollIntoView({block:'center',inline:'center',behavior:'instant'});
    const r=[...e.getClientRects()].find(x=>x.width>0&&x.height>0);
    if(!r)return {error:'CONTROL_COVERED'};
    const x=r.x+r.width/2,y=r.y+r.height/2,top=document.elementFromPoint(x,y);
    return top&&[e,...partners].some(p=>p===top||p.contains(top)||top.contains(p)&&top.matches('label'))?{x,y}:{error:'CONTROL_COVERED'};
  };
  const blocked=e=>e.matches(':disabled')||e.getAttribute('aria-disabled')==='true';
  const changed=e=>{for(const type of ['input','change'])e.dispatchEvent(new Event(type,{bubbles:true}));return {done:true};};
  return {
    ready:()=>document.readyState==='complete',
    started:()=>performance.timeOrigin,
    seen:()=>document.body?tidy(document.body.innerText).slice(0,1000):'',
    says:(text,wanted)=>has(text,wanted),
    text:wanted=>!!document.body&&contains(document.body,wanted),
    near(label,wanted){
      const blocks=[],values=[];
      for(const e of document.querySelectorAll('[aria-label],[aria-labelledby],input,output,textarea'))
        if(names(e).some(x=>key(x)===key(label)||short(x)===key(label))&&shown(e)){
          blocks.push(e);if(typeof e.value==='string')values.push(e.value);
        }
      const escaped=key(label).replace(/[.*+?^${}()|[\]\\\/]/g,'\\$&');
      const starts=new RegExp('^'+escaped+'(?:\\s*\\([^()]*\\))?(?:\\s*:|[\\s:=*\u2013\u2014-]*(?:$|[^\\p{L}\\s:=*\u2013\u2014-]))','iu');
      for(const leaf of pieces(document.body,text=>text.split('\n').some(l=>starts.test(tidy(l))))){
        let block=leaf;
        if(leaf.tagName==='DT'&&leaf.nextElementSibling)block=leaf.nextElementSibling;
        else while(block!==document.body&&[key(block.innerText),short(block.innerText)].includes(key(label)))block=block.parentElement;
        if(block!==document.body)blocks.push(block);
      }
      if(!blocks.length)return {error:'LABEL_NOT_FOUND'};
      return {found:blocks.some(b=>contains(b,wanted))||values.some(v=>has(v,wanted)),
        seen:tidy(blocks.map(b=>b.innerText).concat(values).join(' ')).slice(0,1000)};
    },
    button(wanted){
      const {e,error}=button(wanted);
      return error?{error}:blocked(e)?{error:'BUTTON_DISABLED'}:point(e);
    },
    field(wanted){
      const {e,error}=field(wanted);if(error)return {error};
      if(blocked(e)||e.readOnly)return {error:'FIELD_NOT_EDITABLE'};
      const labels=[...(e.labels??[])],tickable=['checkbox','radio'].includes(e.type);
      const target=shown(e)?e:labels.find(shown);
      return {...point(target,labels),tickable,ticked:e.checked===true,list:e instanceof HTMLSelectElement,
        direct:['date','time','datetime-local','month','week','color','range'].includes(e.type)};
    },
    value(wanted){
      const {e,error}=field(wanted);if(error)return {error};
      return {value:e instanceof HTMLSelectElement?tidy(e.selectedOptions[0]?.text??''):e.value??e.innerText};
    },
    select(wanted){
      const {e,error}=field(wanted);if(error)return {error};
      e.focus();
      if(typeof e.select==='function')e.select();else getSelection().selectAllChildren(e);
      return {done:true};
    },
    set(wanted,value){
      const {e,error}=field(wanted);if(error)return {error};
      e.focus();e.value=value;
      return e.value===value?changed(e):{error:'CONTROL_DID_NOT_CHANGE'};
    },
    choose(wanted,option){
      const {e,error}=field(wanted);if(error)return {error};
      if(!(e instanceof HTMLSelectElement))return {error:'OPTION_NOT_FOUND'};
      const found=[...e.options].filter(o=>key(o.text)===key(option)&&!o.disabled);
      if(found.length!==1)return {error:'OPTION_NOT_FOUND'};
      e.focus();e.selectedIndex=found[0].index;return changed(e);
    }
  };
}
const TOOLS='('+pageTools+')()';
// Reads the messages of alert, confirm and prompt, which stop the page until they are answered.
export function watchDialogs(stream,answer){
  let rest='',count=0;
  stream.on('data',chunk=>{
    const parts=(rest+chunk.toString('latin1')).split('\0');rest=parts.pop();
    for(const part of parts)if(part.includes('"Page.javascriptDialogOpening"')){
      let event;try{event=JSON.parse(Buffer.from(part,'latin1').toString('utf8'));}catch{continue;}
      // A page that never stops asking is left waiting, and is then reported as not responding.
      if(event.method==='Page.javascriptDialogOpening'&&++count<=50)answer(String(event.params?.message??'').slice(0,1000));
    }
  });
}
const KEYS={Enter:13,Escape:27,Tab:9,Backspace:8,Delete:46,ArrowLeft:37,ArrowUp:38,ArrowRight:39,ArrowDown:40};

export function createSimplePage(transport,sessionId,origin,pages,assertActive=()=>{},{dialogs=[],waitMs=3000,settleMs=300}={}){
  // A page can hang itself. If the browser still answers, that is the page's fault, not the check's.
  async function send(method,params={}){
    assertActive();
    try{return await transport.send(method,params,sessionId,5000);}
    catch(e){
      if(!/^BROWSER_(?:COMMAND_)?TIMEOUT/.test(e?.message??''))throw e;
      await transport.send('Browser.getVersion',{},undefined,2000);
      throw new PageFailure('PAGE_STOPPED_RESPONDING');
    }
  }
  function checkAddress(frame){
    let url;try{url=new URL(frame?.unreachableUrl??frame?.url);}catch{url=null;}
    if(url?.origin!==origin)throw new PageFailure('PAGE_LEFT_PROJECT');
    if(!pages.has(url.pathname==='/'?'index.html':url.pathname.slice(1)))throw new PageFailure('PAGE_NOT_FOUND',url.pathname);
  }
  // The page may be loading the next page at this moment, so a failed read is tried again.
  async function read(expression){
    const until=Date.now()+5000;
    for(;;){
      let reply;
      try{
        const {frameTree}=await send('Page.getFrameTree');
        checkAddress(frameTree?.frame);
        const world=await send('Page.createIsolatedWorld',{frameId:frameTree.frame.id,worldName:'ca-simple-web'});
        reply=await send('Runtime.evaluate',{expression,returnByValue:true,contextId:world.executionContextId});
      }catch(e){if(e?.message!=='BROWSER_PROTOCOL_ERROR'||Date.now()>=until)throw e;}
      if(reply&&!reply.exceptionDetails)return reply.result?.value;
      if(Date.now()>=until)fail('SIMPLE_WEB_PAGE_READ_FAILED');
      await sleep(50);
    }
  }
  const ask=(name,...values)=>read(TOOLS+'.'+name+'('+values.map(v=>JSON.stringify(v)).join(',')+')');
  async function loaded(){
    const until=Date.now()+10000;
    while(await ask('ready')!==true){
      if(Date.now()>=until)throw new PageFailure('PAGE_STOPPED_RESPONDING');
      await sleep(50);
    }
  }
  // Waits a short time, as a person would, for something to appear.
  async function until(probe,done){
    const end=Date.now()+waitMs;
    for(;;){
      const value=await probe();
      if(done(value)||Date.now()>=end)return value;
      await sleep(100);
    }
  }
  const found=async probe=>{
    const value=await until(probe,x=>!x.error);
    if(value.error)throw new PageFailure(value.error,await ask('seen'));
    return value;
  };
  async function clickAt({x,y}){
    const mouse=type=>send('Input.dispatchMouseEvent',{type,x,y,...(type==='mouseMoved'?{}:{button:'left',clickCount:1})});
    for(const type of ['mouseMoved','mousePressed','mouseReleased'])await mouse(type);
    await sleep(50);await loaded();
  }
  async function press(name){
    const code=KEYS[name],text=name==='Enter'?'\r':undefined;
    await send('Input.dispatchKeyEvent',{type:'keyDown',key:name,code:name,windowsVirtualKeyCode:code,...(text?{text,unmodifiedText:text}:{})});
    await send('Input.dispatchKeyEvent',{type:'keyUp',key:name,code:name,windowsVirtualKeyCode:code});
  }
  async function typeText(text){
    for(const char of text){
      if(!/[\x20-\x7e]/.test(char)){await send('Input.insertText',{text:char});continue;}
      const code=/[a-z0-9 ]/i.test(char)?char.toUpperCase().charCodeAt(0):0;
      await send('Input.dispatchKeyEvent',{type:'keyDown',key:char,windowsVirtualKeyCode:code,text:char,unmodifiedText:char});
      await send('Input.dispatchKeyEvent',{type:'keyUp',key:char,windowsVirtualKeyCode:code});
    }
  }
  const editable=async field=>{
    const target=await found(()=>ask('field',field));
    if(target.tickable||target.list)throw new PageFailure('FIELD_NOT_EDITABLE');
    return target;
  };
  async function tick(field,wanted){
    const target=await found(()=>ask('field',field));
    if(!target.tickable)throw new PageFailure('FIELD_NOT_EDITABLE');
    if(target.ticked===wanted)return;
    await clickAt(target);
    if((await found(()=>ask('field',field))).ticked!==wanted)throw new PageFailure('CONTROL_DID_NOT_CHANGE');
  }
  async function navigate(page){
    if(!pages.has(page))throw new PageFailure('PAGE_NOT_FOUND',page);
    // A new tab may still be opening its empty page, which cancels the first try. The file exists,
    // so a load that keeps failing is a fault of the check and never of the project.
    for(let tries=1;;tries++){
      const {errorText}=await send('Page.navigate',{url:origin+'/'+page});
      if(!errorText)break;
      if(errorText!=='net::ERR_ABORTED'||tries===5)fail('SIMPLE_WEB_NAVIGATION_FAILED');
      await sleep(200);
    }
    await loaded();
  }
  const actions={
    open:({page})=>navigate(page),
    async type({field,text}){
      const target=await editable(field);
      if(target.direct){await found(()=>ask('set',field,text));return;}
      await clickAt(target);await found(()=>ask('select',field));
      if(text==='')await press('Delete');else await typeText(text);
    },
    async choose({field,option}){await found(()=>ask('field',field));await found(()=>ask('choose',field,option));},
    tick:({field})=>tick(field,true),
    untick:({field})=>tick(field,false),
    async click({name}){await clickAt(await found(()=>ask('button',name)));},
    async press({key}){await press(key);await sleep(50);await loaded();},
    async reload(){
      const before=await ask('started');
      await send('Page.reload',{ignoreCache:true});
      const end=Date.now()+10000;
      while(await ask('started')===before){
        if(Date.now()>=end)throw new PageFailure('PAGE_STOPPED_RESPONDING');
        await sleep(50);
      }
      await loaded();
    },
    async expect({text}){
      const shown=async()=>{
        if(await ask('text',text))return true;
        for(const message of dialogs)if(await ask('says',message,text))return true;
        return false;
      };
      if(!await until(shown,x=>x))throw new PageFailure('TEXT_NOT_FOUND',await ask('seen'));
    },
    async 'expect-near'({near,text}){
      const value=await until(()=>ask('near',near,text),x=>x.found);
      if(value.error)throw new PageFailure(value.error,await ask('seen'));
      if(!value.found)throw new PageFailure('TEXT_NOT_FOUND',value.seen);
    },
    async 'expect-missing'({text}){
      // Give the page a moment first: "not there yet" is not the same as "not there".
      await sleep(settleMs);
      if(await until(()=>ask('text',text),x=>!x))throw new PageFailure('TEXT_STILL_THERE',await ask('seen'));
    },
    async 'expect-field'({field,text}){
      const {value}=await until(async()=>found(()=>ask('value',field)),x=>x.value===text);
      if(value!==text)throw new PageFailure('FIELD_VALUE_DIFFERENT',value);
    }
  };
  let failure=null;
  return Object.freeze({
    page:Object.freeze({async run(step){
      if(failure)throw failure;
      // A message belongs to the step that caused it.
      if(!isCheck(step.action))dialogs.length=0;
      await actions[step.action](step);
    }}),
    // A first page that hangs or is missing fails the test, and must not stop the other tests.
    async navigate(){
      try{await navigate('index.html');}catch(e){if(!(e instanceof PageFailure))throw e;failure=e;}
    }
  });
}

function chromium(){
  for(const folder of fs.readdirSync('/ms-playwright').filter(n=>/^chromium-\d+$/.test(n)).sort())
    for(const relative of ['chrome-linux64/chrome','chrome-linux/chrome']){
      const file=path.join('/ms-playwright',folder,relative);
      if(fs.existsSync(file)&&fs.statSync(file).isFile())return file;
    }
  fail('FULL_CHROMIUM_REQUIRED');
}
// Every test gets a new browser with an empty profile. Only the container calls this.
export function createSimpleWebDriver(origin,pages){
  if(process.platform!=='linux'||process.getuid?.()!==1000)fail('CANDIDATE_GUEST_REQUIRED');
  return openSimpleWebDriver(origin,pages,{temporary:'/tmp',browser:chromium(),
    environment:root=>({HOME:root,PATH:process.env.PATH,XDG_CONFIG_HOME:root+'/config',XDG_CACHE_HOME:root+'/cache',XDG_RUNTIME_DIR:root+'/runtime'})});
}
export function openSimpleWebDriver(origin,pages,{temporary,browser,environment}){
  return createCandidateSessionManager(origin,{
    createProfile(){
      const root=fs.mkdtempSync(path.join(temporary,'ca-simple-web-'));
      for(const name of ['profile','config','cache','runtime'])fs.mkdirSync(path.join(root,name),{mode:0o700});
      return root;
    },
    removeProfile:root=>fs.rmSync(root,{recursive:true,force:true,maxRetries:5}),
    async launch(root,address,assertActive){
      const child=spawn(browser,[...QUALIFICATION_BROWSER_ARGS,'--user-data-dir='+path.join(root,'profile'),'about:blank'],
        {env:environment(root),stdio:['ignore','ignore','pipe','pipe','pipe']});
      child.stderr.resume();
      const transport=createPipeTransport(child);
      let closing;
      const close=()=>closing??=closeBrowserProcess(child,transport);
      try{
        await transport.send('Browser.getVersion');
        const {targetId}=await transport.send('Target.createTarget',{url:'about:blank'});
        const {sessionId}=await transport.send('Target.attachToTarget',{targetId,flatten:true});
        if(typeof sessionId!=='string')fail('CANDIDATE_BROWSER_ATTACH_FAILED');
        const dialogs=[];
        watchDialogs(child.stdio[4],message=>{
          dialogs.push(message);
          transport.send('Page.handleJavaScriptDialog',{accept:true},sessionId).catch(()=>{});
        });
        await transport.send('Page.enable',{},sessionId);
        return {...createSimplePage(transport,sessionId,address,pages,assertActive,{dialogs}),close};
      }catch(e){await close();throw e;}
    }
  });
}
