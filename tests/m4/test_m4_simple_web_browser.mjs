// Runs the hand-written samples in a real browser on this computer, without Docker. Never use generated code here.
// Skipped when Playwright's Chromium is not installed.
import {describe,test} from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import {openSimpleWebDriver} from '../../tools/m4/simple_web_driver.mjs';
import {runSimpleWeb} from '../../tools/m4/simple_web_run.mjs';
import {SAMPLES,SAMPLE_TESTS,sampleFiles,sampleMatches} from '../../tools/m4/simple_web_samples.mjs';
import {TEST_LIST_CONTRACT} from '../../tools/m4/simple_web_test_list.mjs';
import {request,safe,syntaxProbe} from './simple_web_support.mjs';

function chromium(){
  const root=process.env.PLAYWRIGHT_BROWSERS_PATH||(process.platform==='win32'?
    path.join(process.env.LOCALAPPDATA??'','ms-playwright'):path.join(os.homedir(),'.cache','ms-playwright'));
  if(!fs.existsSync(root))return null;
  for(const folder of fs.readdirSync(root).filter(n=>/^chromium-\d+$/.test(n)).sort().reverse())
    for(const relative of ['chrome-win64/chrome.exe','chrome-win/chrome.exe','chrome-linux64/chrome','chrome-linux/chrome']){
      const file=path.join(root,folder,relative);if(fs.existsSync(file))return file;
    }
  return null;
}
const browser=chromium();
const driver=(origin,pages)=>openSimpleWebDriver(origin,pages,{temporary:os.tmpdir(),browser,environment:()=>process.env});
const run=(files,list=SAMPLE_TESTS)=>runSimpleWeb(request(files,list),
  {securityProbe:async()=>safe(true),sandboxProbe:async()=>true,syntaxProbe,createDriver:driver});

// Every other action, and every way in which a name can be wrong.
const every={'index.html':`<!doctype html><html><head><title>Every action</title></head><body>
<label>Day <input id="day" type="date"></label>
<label><input type="radio" name="size" id="big"> Big</label><label><input type="checkbox" id="extra" checked> Extra</label>
<label>Note <textarea id="note"></textarea></label><label>Locked <input value="7" readonly></label>
<label>Same <input></label><label>Same <input></label>
<button id="go">Go (now)</button><button disabled>Never</button><button id="ask">Ask</button><button id="leave">Leave</button>
<div style="position:relative"><button>Under</button><div style="position:absolute;inset:0;background:#fff"></div></div>
<dl><dt>Cost:</dt><dd>-5.00</dd><dt>Paid</dt><dd>$1,115.00</dd></dl><p>Rest: 12.50 euro</p>
<div><label for="fee">Fee ($):</label><input id="fee"><span>Invalid fee</span></div><p>Status: Paid</p><p>Sum per person 4</p>
<output id="out"></output><script src="app.js"></script></body></html>`,'other.html':'<!doctype html><title>Other</title><p>Other page</p>',
'app.js':`const $=id=>document.getElementById(id);
$('go').onclick=()=>setTimeout(()=>{$('out').textContent=[$('day').value,$('big').checked,$('extra').checked,$('note').value].join(' | ');},400);
$('note').onkeydown=e=>{if(e.key==='Escape')$('out').textContent='escaped';};
$('ask').onclick=()=>{alert('Really?');$('out').textContent=confirm('Sure?')?'yes':'no';};
$('leave').onclick=()=>{location.href='gone.html';};`};
const step=(action,values={})=>({action,...values}),text=(field,value)=>step('type',{field,text:value}),click=name=>step('click',{name});
const see=value=>step('expect',{text:value}),near=(label,value)=>step('expect-near',{near:label,text:value});
const cases=[
  ['form',null,[text('Day','2026-12-24'),step('tick',{field:'Big'}),step('untick',{field:'Extra'}),text('Note','old'),text('Note','na\u00efve <b>5</b>'),
    click('Go'),see('2026-12-24 | true | false | na\u00efve <b>5</b>'),step('expect-field',{field:'Note',text:'na\u00efve <b>5</b>'})]],
  ['keys',null,[text('Note','x'),step('press',{key:'Escape'}),see('escaped')]],
  ['pages',null,[step('open',{page:'other.html'}),see('Other page'),step('open',{page:'index.html'}),step('expect-missing',{text:'Other page'})]],
  ['labels',null,[near('Cost','-5.00'),near('Paid','$1,115.00'),near('Rest','12.50'),near('Locked','7')]],
  ['brackets',null,[near('Fee ($):','invalid'),near('Fee','invalid'),near('Status','Paid')]],
  ['dialogs',null,[click('Ask'),see('Really?'),see('Sure?'),see('yes'),click('Go'),see('false | true')]],
  ['minus','TEXT_NOT_FOUND',[near('Cost','5.00')]],['part','TEXT_NOT_FOUND',[near('Paid','115.00')]],
  ['longer-label','LABEL_NOT_FOUND',[near('Sum','4')]],
  ['no-label','LABEL_NOT_FOUND',[near('Total','5')]],['twice','FIELD_NOT_UNIQUE',[text('Same','1'),see('1')]],
  ['locked','FIELD_NOT_EDITABLE',[text('Locked','8'),see('8')]],['disabled','BUTTON_DISABLED',[click('Never'),see('1')]],
  ['covered','CONTROL_COVERED',[click('Under'),see('1')]],['old-dialog','TEXT_NOT_FOUND',[click('Ask'),click('Go'),see('Really?')]],['gone','PAGE_NOT_FOUND',[click('Leave'),see('1')]]
];
// Three at a time: every test opens its own browser.
describe('simple web samples in a real browser',{skip:!browser&&'Chromium is not installed',concurrency:3},()=>{
  for(const [part,chosen] of [['works',cases.filter(c=>!c[1])],['fails',cases.filter(c=>c[1])]])
    test('every action: '+part,async()=>{
      const {report}=await run(Object.entries(every).map(([path,content])=>({path,content})),{contract:TEST_LIST_CONTRACT,
        tests:chosen.map(([id,,steps])=>({id,title:id,source:{kind:'owner',reference:id},steps}))});
      assert.deepEqual(report.results.map(r=>[r.id,r.reason]),chosen.map(([id,reason])=>[id,reason]),JSON.stringify(report,null,1));
    });
  for(const name of Object.keys(SAMPLES))
    test(name,async()=>{
      const {report}=await run(sampleFiles(name));
      assert.ok(sampleMatches(name,report),JSON.stringify(report,null,1));
    });
});
