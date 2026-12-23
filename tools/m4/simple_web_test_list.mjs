// The test list for a simple web project: plain data, never code. A person approves it, and
// simple_web_test_runner.mjs carries it out. Nothing in a list is ever evaluated as a program.
import {createHash} from 'node:crypto';

export const TEST_LIST_CONTRACT='simple-web-steps-v1';
export const TEST_LIST_LIMITS=Object.freeze({tests:20,steps:30,bytes:65536});
export const TEST_SOURCES=Object.freeze(['requirement','owner','bug-report','existing-project']);
export const PRESS_KEYS=Object.freeze(['Enter','Escape','Tab','Backspace','Delete','ArrowUp','ArrowDown','ArrowLeft','ArrowRight']);

const exact=(x,keys)=>x!==null&&typeof x==='object'&&!Array.isArray(x)&&
  Object.keys(x).length===keys.length&&keys.every(k=>Object.hasOwn(x,k));
const line=(x,max,min=1)=>typeof x==='string'&&x.length>=min&&x.length<=max&&x.trim()===x&&!/[\p{Cc}\p{Cf}\u2028\u2029]/u.test(x);
const page=x=>typeof x==='string'&&x.length<=140&&/^(?:[A-Za-z0-9_-]+\/){0,3}[A-Za-z0-9_-]+\.html$/.test(x);
const name=x=>line(x,120);

// Every action, the values it needs, and the ones it may also have.
const ACTIONS=Object.freeze({
  open:{page},
  type:{field:name,text:x=>typeof x==='string'&&(x===''||line(x,200))},
  choose:{field:name,option:name},
  tick:{field:name},
  untick:{field:name},
  click:{name},
  press:{key:x=>PRESS_KEYS.includes(x)},
  reload:{},
  restart:{},
  expect:{text:x=>line(x,200)},
  'expect-near':{near:name,text:x=>line(x,200)},
  'expect-missing':{text:x=>line(x,200)},
  'expect-field':{field:name,text:x=>typeof x==='string'&&(x===''||line(x,200))}
});
export const isCheck=action=>action.startsWith('expect');

export class TestListError extends Error{
  constructor(code,detail){super(code);this.detail=detail;}
}
const fail=(code,detail)=>{throw new TestListError(code,detail);};

function checkStep(step,where){
  const values=Object.hasOwn(ACTIONS,step?.action??'')?ACTIONS[step.action]:null;
  if(!values)fail('TEST_LIST_ACTION_UNKNOWN',where);
  const keys=Object.keys(values);
  if(!exact(step,['action',...keys])||keys.some(k=>!values[k](step[k])))fail('TEST_LIST_STEP_INVALID',where);
  return Object.freeze(Object.fromEntries(['action',...keys].map(k=>[k,step[k]])));
}
function checkTest(test,index,ids){
  const where='test '+(index+1);
  if(!exact(test,['id','title','source','steps'])||!/^[a-z0-9][a-z0-9-]{0,39}$/.test(test.id)||ids.has(test.id)||
    !line(test.title,200)||!exact(test.source,['kind','reference'])||!TEST_SOURCES.includes(test.source.kind)||
    !line(test.source.reference,200))fail('TEST_LIST_TEST_INVALID',where);
  ids.add(test.id);
  if(!Array.isArray(test.steps)||test.steps.length<1||test.steps.length>TEST_LIST_LIMITS.steps)
    fail('TEST_LIST_TEST_INVALID',where);
  const steps=test.steps.map((step,i)=>checkStep(step,where+', step '+(i+1)));
  // A test that ends without a check could never fail for the thing it just did.
  if(!isCheck(steps.at(-1).action))fail('TEST_LIST_CHECK_REQUIRED',where);
  if(steps.filter(s=>s.action==='restart').length>1)fail('TEST_LIST_STEP_INVALID',where);
  return Object.freeze({id:test.id,title:test.title,
    source:Object.freeze({kind:test.source.kind,reference:test.source.reference}),steps:Object.freeze(steps)});
}
// Returns a frozen copy with one fixed key order, so the same list always has the same fingerprint.
export function checkTestList(list){
  if(!exact(list,['contract','tests'])||list.contract!==TEST_LIST_CONTRACT||!Array.isArray(list.tests)||
    list.tests.length<1||list.tests.length>TEST_LIST_LIMITS.tests)fail('TEST_LIST_INVALID','list');
  const ids=new Set();
  const checked=Object.freeze({contract:TEST_LIST_CONTRACT,
    tests:Object.freeze(list.tests.map((test,i)=>checkTest(test,i,ids)))});
  if(Buffer.byteLength(JSON.stringify(checked))>TEST_LIST_LIMITS.bytes)fail('TEST_LIST_INVALID','list');
  return checked;
}
export const testListSha256=list=>createHash('sha256').update(JSON.stringify(checkTestList(list))).digest('hex');
