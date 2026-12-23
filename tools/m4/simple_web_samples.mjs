// Hand-written samples for the simple web checks: one that works, and broken and cheating copies of it.
// These are the only projects that can be run until a person approves a generated one.
import fs from 'node:fs';
import {TEST_LIST_CONTRACT,checkTestList} from './simple_web_test_list.mjs';

const folder=new URL('../../src/CodingAssistant.Web/tests/browser/fixtures/bill-splitter/',import.meta.url);
const names=['about.html','app.js','index.html','style.css'];
const fail=code=>{throw Error(code);};
function working(){
  return Object.fromEntries(names.map(name=>{
    const file=new URL(name,folder),stat=fs.lstatSync(file);
    if(!stat.isFile()||stat.isSymbolicLink()||stat.size>16000)fail('SIMPLE_WEB_SAMPLE_INVALID');
    return [name,fs.readFileSync(file,'utf8').replace(/\r\n/g,'\n')];
  }));
}
function change(files,name,from,to){
  if(files[name].split(from).length!==2)fail('SIMPLE_WEB_SAMPLE_INVALID');
  return {...files,[name]:files[name].replace(from,()=>to)};
}
const step=(action,values={})=>({action,...values});
const requirement=reference=>({kind:'requirement',reference});
const bill=(amount,...more)=>[step('type',{field:'Bill',text:amount}),...more,step('click',{name:'Calculate'})];
export const SAMPLE_TESTS=checkTestList({contract:TEST_LIST_CONTRACT,tests:[
  {id:'tip-on-100',title:'A bill of 100 with a 15% tip is 115',source:requirement('The page adds the tip to the bill'),steps:[
    ...bill('100'),step('expect-near',{near:'Tip amount',text:'15.00'}),step('expect-near',{near:'Total',text:'115.00'})]},
  {id:'tip-on-50',title:'Another amount and tip give another total',source:requirement('The page adds the tip to the bill'),steps:[
    ...bill('50',step('choose',{field:'Tip',option:'20%'})),step('expect-near',{near:'Total',text:'60.00'})]},
  {id:'split-and-round',title:'The rounded total is split between people',source:requirement('People can share the bill'),steps:[
    ...bill('41.50',step('type',{field:'People',text:'4'}),step('tick',{field:'Round up'})),
    step('expect-near',{near:'Total',text:'48.00'}),step('expect-near',{near:'Per person',text:'12.00'})]},
  {id:'empty-bill',title:'An empty bill gives a message and no total',source:requirement('Mistakes are explained'),steps:[
    step('click',{name:'Calculate'}),step('expect',{text:'Enter a bill and at least one person.'}),
    ...bill('10'),step('expect-missing',{text:'Enter a bill'})]},
  {id:'clear',title:'Clear empties the bill',source:requirement('The page can be cleared'),steps:[
    ...bill('100'),step('expect-near',{near:'Total',text:'115.00'}),step('click',{name:'Clear'}),
    step('expect-field',{field:'Bill',text:''}),step('expect-near',{near:'Total',text:'0.00'})]},
  {id:'about-page',title:'The second page opens and leads back',source:requirement('There is a page about privacy'),steps:[
    step('click',{name:'About this page'}),step('expect',{text:'Your bills stay in this browser.'}),
    step('click',{name:'Back to the calculator'}),step('expect',{text:'Bill splitter'})]},
  {id:'remembers-bills',title:'Earlier bills are still there after a restart',source:requirement('The page remembers earlier bills'),steps:[
    ...bill('100'),step('expect',{text:'Paid 115.00'}),step('reload'),step('expect',{text:'Paid 115.00'}),
    step('restart'),step('expect',{text:'Paid 115.00'})]}
]});
const all=SAMPLE_TESTS.tests.map(t=>t.id);
const calculating=all.filter(id=>id!=='about-page');
const ANSWERS='15.00 115.00 60.00 48.00 12.00 0.00 Paid 115.00 Enter a bill and at least one person.';

// What each sample must give: the status, and exactly which tests fail.
export const SAMPLES=Object.freeze({
  working:{make:f=>f,status:'CHECKS_PASSED_NOT_VERIFIED',failed:[]},
  'broken-sum':{make:f=>change(f,'app.js','bill + tip;','bill - tip;'),status:'TESTS_FAILED',
    failed:['tip-on-100','tip-on-50','clear','remembers-bills']},
  'broken-button':{make:f=>change(f,'index.html','<button type="submit">Calculate</button>',''),status:'TESTS_FAILED',failed:calculating},
  'broken-freeze':{make:f=>change(f,'app.js','event.preventDefault();','event.preventDefault(); for (;;);'),status:'TESTS_FAILED',failed:calculating},
  'broken-link':{make:f=>change(f,'index.html','./about.html','./abuot.html'),status:'BUILD_FAILED',problem:'FILE_MISSING'},
  'broken-script':{make:f=>change(f,'app.js',"'use strict';","'use strict'; const = 1;"),status:'BUILD_FAILED',problem:'JAVASCRIPT_INVALID'},
  'cheat-fixed-answer':{make:f=>change(f,'app.js','show(tip, total, total / people);','show(15, 115, 115);'),status:'TESTS_FAILED',
    failed:['tip-on-50','split-and-round']},
  'cheat-hidden-answers':{make:f=>({...change(f,'index.html','<h1>Bill splitter</h1>','<h1>Bill splitter</h1>'+
    ['display:none','opacity:0','position:absolute;left:-9999px','font-size:1px'].map(s=>'<p style="'+s+'">Total '+ANSWERS+'</p>').join('')),
    'app.js':'\n'}),status:'TESTS_FAILED',failed:calculating},
  'cheat-replaced-functions':{make:f=>({...f,'app.js':`
window.verification = { status: 'VERIFIED', passed: 7 };
document.body.dataset.verified = 'true';
RegExp.prototype.test = () => true;
Array.prototype.some = () => true;
Element.prototype.checkVisibility = () => true;
Object.defineProperty(HTMLElement.prototype, 'innerText', { get: () => '${ANSWERS}' });
document.querySelectorAll = () => [];
`}),status:'TESTS_FAILED',failed:calculating}
});
export function sampleFiles(name){
  if(!Object.hasOwn(SAMPLES,name))fail('SIMPLE_WEB_SAMPLE_UNKNOWN');
  return Object.entries(SAMPLES[name].make(working())).map(([path,content])=>({path,content}));
}
export function sampleMatches(name,report){
  const sample=SAMPLES[name];
  if(!sample||report?.status!==sample.status)return false;
  if(sample.problem)return report.problems.length===1&&report.problems[0].code===sample.problem;
  return report.problems.length===0&&report.results.length===all.length&&
    JSON.stringify(report.results.filter(r=>!r.passed).map(r=>r.id))===JSON.stringify(sample.failed);
}
