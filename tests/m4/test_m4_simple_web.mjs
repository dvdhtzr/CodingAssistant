import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import {spawnSync} from 'node:child_process';
import {TestListError,checkTestList,testListSha256,TEST_LIST_CONTRACT} from '../../tools/m4/simple_web_test_list.mjs';
import {inspectSimpleWebFiles} from '../../tools/m4/simple_web_page_check.mjs';
import {parseSimpleWebReport,emptyReport,BINDINGS} from '../../tools/m4/simple_web_report.mjs';
import {PageFailure,printable} from '../../tools/m4/simple_web_driver.mjs';
import {runTestList} from '../../tools/m4/simple_web_test_runner.mjs';
import {runSimpleWeb} from '../../tools/m4/simple_web_run.mjs';
import {bindSimpleWebFiles,simpleWebBundle,simpleWebTransport,GUEST_MODULES} from '../../tools/m4/simple_web_bundle.mjs';
import {prepareSimpleWebPolicy} from '../../tools/m4/simple_web_policy.mjs';
import {parseSimpleWebStream,runInContainer} from '../../tools/m4/simple_web_container.mjs';
import {main} from '../../tools/m4/windows_simple_web_qualification.mjs';
import {SAMPLES,SAMPLE_TESTS,sampleFiles,sampleMatches} from '../../tools/m4/simple_web_samples.mjs';
import {PassThrough} from 'node:stream';
import {allowedVersions,main as projectMain,parseRequest,runProject} from '../../tools/m4/simple_web_project.mjs';
import {clearReceipt,imageDigest,receiptPath,toolsSha256,writeReceipt} from '../../tools/m4/simple_web_receipt.mjs';
import {readArchivedPilotAttempt,readPilotAttempt} from '../../tools/m4/static_web_pilot_attempt_journal.mjs';
import {digest,request,safe,syntaxProbe} from './simple_web_support.mjs';

const one=(steps,more={})=>({contract:TEST_LIST_CONTRACT,tests:[{id:'a',title:'A',source:{kind:'owner',reference:'said so'},steps,...more}]});
const expect={action:'expect',text:'5'};
const page=body=>'<!doctype html><html><head><title>x</title></head><body>'+body+'</body></html>';
const problems=files=>inspectSimpleWebFiles(Object.entries(files).map(([path,content])=>({path,content})),syntaxProbe).map(p=>p.code+' '+p.file);

test('a test list is data with known actions only',()=>{
  const list=checkTestList(one([{action:'type',field:'Bill',text:'100'},expect]));
  assert.equal(testListSha256(list),testListSha256(one([{text:'100',field:'Bill',action:'type'},expect])));
  assert.notEqual(testListSha256(list),testListSha256(one([{action:'type',field:'Bill',text:'101'},expect])));
  for(const [bad,code] of [
    [one([{action:'run',code:'1'},expect]),'ACTION_UNKNOWN'],
    [one([{action:'constructor'},expect]),'ACTION_UNKNOWN'],
    [one([{action:'click',name:'Go',selector:'#go'},expect]),'STEP_INVALID'],
    [one([{action:'open',page:'https://example.com/a.html'},expect]),'STEP_INVALID'],
    [one([{action:'open',page:'../a.html'},expect]),'STEP_INVALID'],
    [one([{action:'press',key:'F5'},expect]),'STEP_INVALID'],
    [one([{action:'expect',text:''}]),'STEP_INVALID'],
    [one([expect,{action:'click',name:'Go'}]),'CHECK_REQUIRED'],
    [one([]),'TEST_INVALID'],
    [one([expect],{source:{kind:'model',reference:'x'}}),'TEST_INVALID'],
    [{...one([expect]),extra:1},'LIST_INVALID'],
    [{contract:TEST_LIST_CONTRACT,tests:[...one([expect]).tests,...one([expect]).tests]},'TEST_INVALID']
  ])assert.throws(()=>checkTestList(bad),e=>e instanceof TestListError&&e.message.endsWith(code),JSON.stringify(bad));
});

test('ordinary pages with forms, tables and more pages are accepted',()=>{
  assert.deepEqual(problems(Object.fromEntries(sampleFiles('working').map(f=>[f.path,f.content]))),[]);
  assert.deepEqual(problems({
    'index.html':page('<img src="data:image/png;base64,AA=="><input value="a>b" disabled><a href="pages/two.html?x=1#top">two</a><a href="https://example.com">out</a><a href="#top">up</a><script type="module" src="js/a.js"></script><script>let ok=1;</script>'),
    'pages/two.html':page('<a href="/">home</a><!-- <script src="gone.js"></script> -->'),
    'js/a.js':"import {b} from './b.js';",'js/b.js':'export const b=1;','data.json':'{}'}),[]);
});

test('each mistake in the files is named',()=>{
  const index=page('hello');
  assert.deepEqual(problems({'about.html':index}),['FIRST_PAGE_MISSING index.html']);
  assert.deepEqual(problems({'index.html':page('<script src="https://cdn.example/x.js"></script>')}),['OUTSIDE_RESOURCE index.html']);
  assert.deepEqual(problems({'index.html':page('<script src="../x.js"></script>')}),['OUTSIDE_RESOURCE index.html']);
  assert.deepEqual(problems({'index.html':page('<SCRIPT SRC=app.js></SCRIPT>')}),['FILE_MISSING index.html']);
  assert.deepEqual(problems({'index.html':page('<a href="nope.html">x</a>')}),['FILE_MISSING index.html']);
  assert.deepEqual(problems({'index.html':index,'a.css':'@import "//x.example/a.css"; b{background:url(gone.png)}'}),
    ['FILE_MISSING a.css','OUTSIDE_RESOURCE a.css'].sort((a,b)=>b.localeCompare(a)));
  assert.deepEqual(problems({'index.html':page('<script>let = ;</script>')}),['JAVASCRIPT_INVALID index.html']);
  assert.deepEqual(problems({'index.html':page('<base href="https://example.com/">')}),['BASE_TAG_NOT_SUPPORTED index.html']);
  assert.deepEqual(problems({'index.html':index,'a.json':'{'}),['JSON_INVALID a.json']);
});

test('a large hostile page is read quickly',()=>{
  const start=Date.now();
  for(const piece of ['<a ','<!--','<a b="','<script>','url(','<a b=c/','import "./'])
    problems({'index.html':piece.repeat(Math.floor(65000/piece.length))});
  assert.ok(Date.now()-start<5000,'took '+(Date.now()-start)+' ms');
});

const list=checkTestList({contract:TEST_LIST_CONTRACT,tests:['first','second'].map(id=>({...one([{action:'click',name:'Go'},expect]).tests[0],id}))});
function sessions(run){
  const log=[];
  return {log,open:async()=>({page:{run},restart:async()=>({run}),close:async()=>{log.push('closed');}})};
}
test('a failing test is reported with its step, and the next test still runs',async()=>{
  const results=[];let calls=0;
  const {open,log}=sessions(async()=>{if(++calls===2)throw new PageFailure('TEXT_NOT_FOUND','saw\u0000 6');});
  await runTestList(open,list,r=>results.push(r));
  assert.deepEqual(results,[{id:'first',passed:false,step:2,reason:'TEXT_NOT_FOUND',seen:'saw 6'},
    {id:'second',passed:true,step:null,reason:null,seen:''}]);
  assert.deepEqual(log,['closed','closed']);
});
test('a fault of the check is never called a failed test',async()=>{
  const results=[],{open,log}=sessions(async()=>{throw Error('BROWSER_PIPE_CLOSED');});
  await assert.rejects(runTestList(open,list,r=>results.push(r)),/BROWSER_PIPE_CLOSED/);
  assert.deepEqual([results,log],[[],['closed']]);
});
test('text taken from a page is short and printable, also after cutting',()=>{
  for(const text of ['a'.repeat(239)+' '+'b'.repeat(9),'a'.repeat(239)+'\u{1F600}','\u202Ex\u0007'])
    assert.equal(printable(printable(text)),printable(text));
});

const operations=(change={})=>({securityProbe:async()=>safe(true),sandboxProbe:async()=>true,syntaxProbe,
  openServer:async()=>({origin:'http://127.0.0.1:1',close:async()=>{}}),
  createDriver:async()=>({openFresh:sessions(async()=>{}).open,close:async()=>{}}),...change});
const runWorking=change=>runSimpleWeb(request(sampleFiles('working'),SAMPLE_TESTS),operations(change));
test('a complete run passes only when every part of it was confirmed',async()=>{
  assert.equal((await runWorking()).report.status,'CHECKS_PASSED_NOT_VERIFIED');
  const never=async()=>{throw Error('must not start');};
  for(const change of [{securityProbe:async()=>({...safe(true),git_remote_denied:false}),sandboxProbe:never,openServer:never},
    {sandboxProbe:async()=>false,openServer:never},
    {createDriver:async()=>({openFresh:sessions(async()=>{}).open,close:async()=>{throw Error('x');}})},
    {openServer:async()=>({origin:'x',close:async()=>{throw Error('x');}})},
    {createDriver:async()=>({openFresh:async()=>{throw Error('BROWSER_PIPE_CLOSED');},close:async()=>{}})}])
    assert.equal((await runWorking(change)).report.status,'VERIFICATION_BLOCKED');
});
test('files or tests that differ from the approved ones are not run',async()=>{
  const good=request(sampleFiles('working'),SAMPLE_TESTS);
  await assert.rejects(runSimpleWeb({...good,testList:list},operations()),/BINDING_CHANGED/);
  const other=await runSimpleWeb({...good,payloadJson:good.payloadJson.replace('Bill splitter','Bull splitter')},operations());
  assert.equal(other.report.status,'VERIFICATION_BLOCKED');
  assert.equal(other.report.checks.files_match,false);
});
test('a report cannot claim more than its own details show',async()=>{
  const {binding}=request(sampleFiles('working'),SAMPLE_TESTS),{raw}=await runWorking(),good=JSON.parse(raw);
  const parse=x=>parseSimpleWebReport(JSON.stringify(x),binding,SAMPLE_TESTS);
  assert.equal(parse({...good,results:good.results.slice(1,1)}).status,'VERIFICATION_BLOCKED');
  for(const bad of [{...good,security:safe(null)},{...good,verified:true},{...good,attemptId:'b'.repeat(32)},
    {...good,results:good.results.slice(1)},{...good,problems:[{code:'FILE_MISSING',file:'a',reference:'b'}]},
    {...good,results:[{...good.results[0],passed:false}]},{...good,results:[{...good.results[0],seen:'\u001b[2J'}]}])
    assert.throws(()=>parse(bad),/REPORT_INVALID/);
  assert.equal(parseSimpleWebReport(JSON.stringify(emptyReport(binding)),binding,SAMPLE_TESTS).status,'VERIFICATION_BLOCKED');
});

test('the program for the container holds only the listed files, and project text only as data',()=>{
  const bundle=simpleWebBundle();
  const tricky=[{path:'index.html',content:page("'+process.exit(0)+'`${1}`")}];
  const transport=simpleWebTransport({bundle,files:tricky,origin:'test',testList:list,policySha256:digest('p'),attemptId:'a'.repeat(32)});
  assert.ok(!transport.source.includes('process.exit(0)+'));
  assert.equal(transport.source.replace(/(from\('|parse\(Buffer\.from\(')[A-Za-z0-9+/=]+'/,"$1__CA_SIMPLE_WEB_INPUT__'"),bundle.source);
  assert.equal(new Set(GUEST_MODULES).size,GUEST_MODULES.length);
  assert.throws(()=>simpleWebTransport({bundle,files:[{path:'../x.html',content:'x'}],origin:'t',testList:list,policySha256:digest('p'),attemptId:'a'.repeat(32)}),/CANDIDATE_ASSET/);
});
test('samples cover good, broken and cheating projects and expectations are strict',()=>{
  assert.equal(new Set(Object.keys(SAMPLES).map(n=>n.split('-')[0])).size,3);
  assert.equal(sampleMatches('working',{status:'TESTS_FAILED',problems:[],results:[]}),false);
  assert.equal(sampleMatches('unknown',{}),false);
  assert.throws(()=>sampleFiles('../x'),/SAMPLE_UNKNOWN/);
});

// A Docker stand-in with the exact answers that the lifecycle asks for.
const image={Id:'sha256:'+'1'.repeat(64),Architecture:'amd64',Os:'linux',
  RepoDigests:['mcr.microsoft.com/playwright@sha256:'+'2'.repeat(64)],Config:{Env:['PATH=/usr/bin'],Volumes:null,ExposedPorts:null}};
const setup=()=>{
  const bundle=simpleWebBundle(),policy=prepareSimpleWebPolicy(image,bundle.adapterSha256,bundle.evaluatorSha256);
  return {policy,transport:simpleWebTransport({bundle,files:sampleFiles('working'),origin:'test',testList:SAMPLE_TESTS,
    policySha256:policy.policySha256,attemptId:'a'.repeat(32)})};
};
function fakeDocker(policy,{tamper=x=>x}={}){
  const id='c'.repeat(64);let args=null,state='none';
  const inspect=()=>{
    const value=flag=>args.find(a=>a.startsWith(flag+'='))?.slice(flag.length+1);
    const labels=Object.fromEntries(args.flatMap((a,i)=>a==='--label'?[args[i+1].split('=')]:[]));
    return tamper({Id:id,Name:'/'+args[args.indexOf('--name')+1],Image:image.Id,State:{Status:state,Running:false,ExitCode:0},
      Config:{Image:image.Id,Labels:labels,User:value('--user'),OpenStdin:true,Tty:false,Entrypoint:['node'],
        Cmd:args.slice(args.indexOf(image.Id)+1),Env:['PATH=/usr/bin',...args.filter(a=>a.startsWith('--env=')).map(a=>a.slice(6))]},
      HostConfig:{NetworkMode:value('--network'),IpcMode:'private',PidMode:'',UTSMode:'',Privileged:false,ReadonlyRootfs:true,Init:true,
        AutoRemove:false,Memory:2147483648,MemorySwap:2147483648,NanoCpus:2000000000,PidsLimit:256,ShmSize:268435456,CapDrop:['ALL'],
        PublishAllPorts:false,RestartPolicy:{Name:'no'},Tmpfs:{'/tmp':value('--tmpfs').slice(5)},
        SecurityOpt:['no-new-privileges','seccomp='+fs.readFileSync(args.find(a=>a.startsWith('--security-opt=seccomp=')).slice(23),'utf8')]},
      Mounts:[]});
  };
  const docker=command=>{
    const ok=x=>({status:0,stdout:typeof x==='string'?x:JSON.stringify(x)});
    if(command[0]==='version')return ok('29.1.2');
    if(command[0]==='image')return ok(image);
    if(command[0]==='context')return command[1]==='show'?ok('desktop-linux'):ok({Endpoints:{docker:{Host:'npipe:////./pipe/dockerDesktopLinuxEngine'}}});
    if(command[0]==='info')return ok({ID:'engine-1',OSType:'linux',Architecture:'x86_64',OperatingSystem:'Docker Desktop',PidsLimit:true,MemoryLimit:true,SecurityOptions:['name=seccomp,profile=unconfined']});
    if(command[0]==='ps')return ok(state==='none'?'':id);
    if(command[0]==='create'){args=command;state='created';return ok(id);}
    if(command[0]==='container')return ok(inspect());
    if(command[0]==='rm'){state='none';return ok(id);}
    return {status:1,stdout:''};
  };
  return {docker,exit:()=>{state='exited';},left:()=>state!=='none'};
}
async function inFolder(work){
  const root=fs.realpathSync(fs.mkdtempSync(path.join(os.tmpdir(),'ca-simple-web-')));
  try{return await work(root);}finally{fs.rmSync(root,{recursive:true,force:true});}
}
async function output(transport,change){
  const input=JSON.parse(Buffer.from(/Buffer\.from\('([A-Za-z0-9+/=]{100,})'/.exec(transport.source)[1],'base64').toString('utf8'));
  let text='';const progress=stage=>{text+=JSON.stringify({kind:'progress',stage})+'\n';};
  progress('START');const {raw}=await runSimpleWeb(input,operations({progress,...change}));progress('COMPLETE');
  return text+raw+'\n';
}
test('a run ends with an archived record and no container',()=>inFolder(async root=>{
  const {policy,transport}=setup(),fake=fakeDocker(policy),stdout=await output(transport);
  const result=await runInContainer({transport,policy,root,engineId:'engine-1',docker:fake.docker,
    attach:async()=>{fake.exit();return {closed:true,status:0,stdout,interrupted:false};}});
  assert.equal(result.reason,null);
  assert.equal(result.status,'CHECKS_PASSED_NOT_VERIFIED');
  assert.deepEqual([result.containerRemoved,result.cleanupDebt,fake.left(),result.executionEnabled],[true,false,false,false]);
  assert.equal(readArchivedPilotAttempt(root,'a'.repeat(32)).identity.policySha256,policy.policySha256);
}));
test('cancelling removes the container and gives no result',()=>inFolder(async root=>{
  const {policy,transport}=setup(),fake=fakeDocker(policy),stop=new AbortController();
  const result=await runInContainer({transport,policy,root,engineId:'engine-1',docker:fake.docker,signal:stop.signal,
    attach:async()=>{stop.abort();return {closed:true,status:null,stdout:'',interrupted:true};}});
  assert.deepEqual([result.reason,result.report,result.containerRemoved,fake.left(),readPilotAttempt(root)],
    ['SIMPLE_WEB_RUN_CANCELLED',null,true,false,null]);
}));
test('an unconfirmed end keeps the attempt open',()=>inFolder(async root=>{
  const {policy,transport}=setup(),fake=fakeDocker(policy);
  const result=await runInContainer({transport,policy,root,engineId:'engine-1',docker:fake.docker,attach:async()=>({closed:false})});
  assert.deepEqual([result.reason,result.cleanupDebt,fake.left()],['SIMPLE_WEB_ATTACH_UNCONFIRMED',true,true]);
  assert.notEqual(readPilotAttempt(root),null);
}));
test('a container with other settings is removed before it starts',async()=>{
  for(const tamper of [x=>({...x,HostConfig:{...x.HostConfig,NetworkMode:'bridge'}}),x=>({...x,HostConfig:{...x.HostConfig,Binds:['C:\\:/c']}}),
    x=>({...x,Config:{...x.Config,User:'0'}})])
    await inFolder(async root=>{
      const {policy,transport}=setup(),fake=fakeDocker(policy,{tamper});
      const result=await runInContainer({transport,policy,root,engineId:'engine-1',docker:fake.docker,attach:()=>assert.fail('must not start')});
      assert.match(result.reason,/^PILOT_CONTAINER_/);
      assert.deepEqual([result.configurationAudited,result.containerRemoved,fake.left()],[false,true,false]);
    });
});
test('output that is out of order, repeated or incomplete is refused',async()=>{
  const {transport}=setup(),{binding,list:tests}=transport,good=await output(transport);
  assert.equal(parseSimpleWebStream(good,binding,tests).passed,tests.tests.length);
  for(const bad of [good.replace('"SECURITY"','"BUILD"'),good+good,good.split('\n').slice(1).join('\n'),'hello\n'+good,
    await output(transport,{sandboxProbe:async()=>false})])
    assert.throws(()=>parseSimpleWebStream(bad,binding,tests));
  assert.deepEqual(BINDINGS.filter(k=>!binding[k]),[]);
});
test('the command accepts no project and stops at the first surprise',async()=>{
  assert.equal(await main([]),0);
  assert.equal(await main(['--run','C:\\project']),2);
  const child=spawnSync(process.execPath,['tools/m4/windows_simple_web_qualification.mjs','--project','x'],{encoding:'utf8',timeout:20000});
  assert.equal(child.status,2);
});
// The same file is checked by CodingAssistant's own tests, so both sides accept and refuse the same lists.
test('test lists follow the contract that CodingAssistant shares',()=>{
  const {good,bad}=JSON.parse(fs.readFileSync(new URL('./web_test_list_contract.json',import.meta.url),'utf8'));
  for(const {list,sha256} of good)assert.equal(testListSha256(list),sha256);
  assert.deepEqual(good[0].list,JSON.parse(JSON.stringify(SAMPLE_TESTS)));
  for(const {list,code} of bad)assert.throws(()=>checkTestList(list),{message:code});
});
const projectRequest=(files=sampleFiles('working'),change={})=>({schemaVersion:1,attemptId:'a'.repeat(32),origin:'engineering-run:'+'b'.repeat(32),
  sourceSha256:bindSimpleWebFiles(files,'x').files.sourceFingerprint,files,testList:SAMPLE_TESTS,
  receipt:{engineVersion:'29.1.2',toolsSha256:toolsSha256(),imageDigest:imageDigest(image)},...change});
test('only the hand-written samples are allowed to run',async()=>{
  const list=JSON.parse(fs.readFileSync('tools/m4/simple_web_allowed_versions.json','utf8'));
  assert.deepEqual(list.samples,Object.fromEntries(Object.keys(SAMPLES).map(n=>[n,bindSimpleWebFiles(sampleFiles(n),'x').files.sourceFingerprint])));
  assert.deepEqual(list.generated,{});
  assert.throws(()=>allowedVersions('{"schemaVersion":1,"samples":{},"generated":{"any":"*"}}'));
  const never=()=>assert.fail('Docker must not be used');
  const other=sampleFiles('working').map(f=>f.path==='app.js'?{...f,content:f.content+'\n'}:f);
  await assert.rejects(runProject(projectRequest(other),{docker:never,attach:never}),{message:'SIMPLE_WEB_VERSION_NOT_ALLOWED'});
  // A request that names an allowed version but brings other files is refused as well.
  await assert.rejects(runProject(projectRequest(other,{sourceSha256:list.samples.working}),{docker:never,attach:never}),{message:'SIMPLE_WEB_SOURCE_CHANGED'});
});
test('an update of Docker, its image or the checks blocks a project before a container exists',()=>inFolder(async root=>{
  const receipt=projectRequest().receipt;
  for(const [change,message] of [[{engineVersion:'29.9.9'},'SIMPLE_WEB_ENGINE_CHANGED'],[{toolsSha256:'0'.repeat(64)},'SIMPLE_WEB_CHECKS_CHANGED'],
    [{imageDigest:'other'},'SIMPLE_WEB_IMAGE_CHANGED']]){
    const fake=fakeDocker(setup().policy);
    await assert.rejects(runProject(projectRequest(undefined,{receipt:{...receipt,...change}}),{root,env:{},docker:fake.docker,platform:'win32',
      attach:()=>assert.fail('must not start')}),{message});
    assert.equal(fake.left(),false);
  }
}));
async function talk(lines,run,{end=true}={}){
  const input=new PassThrough(),output=new PassThrough();let text='';output.on('data',d=>{text+=d;});
  const done=projectMain({input,output,run});
  for(const line of lines)input.write(line+'\n');
  if(end)input.end();
  await done;return text.trim().split('\n').map(JSON.parse);
}
test('stages and one result are written, and cancel or a closed input stops the run',async()=>{
  const request=JSON.stringify(projectRequest());
  const report={status:'TESTS_FAILED',containerId:'c'.repeat(64),containerRemoved:true,cleanupDebt:false,reason:null,report:{problems:[],results:[],security:{}}};
  const lines=await talk([request],async(_,{onStage})=>{onStage('START');return report;},{end:false});
  assert.deepEqual(lines,[{stage:'START'},{result:{...report,attemptId:'a'.repeat(32),report:{problems:[],results:[]}}}]);
  const stopped={...report,status:'VERIFICATION_BLOCKED',report:null,reason:'SIMPLE_WEB_RUN_CANCELLED'};
  const waits=(_,{signal})=>new Promise(resolve=>signal.aborted?resolve(stopped):signal.addEventListener('abort',()=>resolve(stopped)));
  for(const [sent,end] of [[[request,'cancel'],false],[[request],true]])
    assert.equal((await talk(sent,waits,{end})).at(-1).result.reason,'SIMPLE_WEB_RUN_CANCELLED');
  for(const bad of ['','{}',JSON.stringify({...projectRequest(),allowed:['x']}),JSON.stringify(projectRequest(undefined,{attemptId:'../x'}))]){
    assert.throws(()=>parseRequest(bad),{message:'SIMPLE_WEB_REQUEST_INVALID'});
    assert.equal((await talk([bad],()=>assert.fail('must not run'))).at(-1).result.status,'VERIFICATION_BLOCKED');
  }
});
test('the record of a passed safety check names the exact programs and can be removed',()=>inFolder(async root=>{
  const env={LOCALAPPDATA:root,CA_PILOT_DOCKER_EXE:process.execPath,CA_PILOT_DOCKER_SHA256:'d'.repeat(64),CA_PILOT_NODE_SHA256:'e'.repeat(64)};
  assert.throws(()=>writeReceipt('main',{env}),{message:'SIMPLE_WEB_RECEIPT_COMMIT_REQUIRED'});
  writeReceipt('f'.repeat(40),{env,docker:()=>({status:0,stdout:'29.1.2\n'}),image});
  const saved=JSON.parse(fs.readFileSync(receiptPath(env),'utf8'));
  assert.deepEqual([saved.status,saved.engineVersion,saved.toolsSha256,saved.imageDigest],['PASSED','29.1.2',toolsSha256(),imageDigest(image)]);
  clearReceipt(env);clearReceipt(env);
  assert.equal(fs.existsSync(receiptPath(env)),false);
}));
