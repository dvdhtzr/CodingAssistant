import {createHash} from 'node:crypto';
import vm from 'node:vm';
import {SECURITY_CASES} from '../../tools/m4/windows_aet8_trusted_guest.mjs';
import {testListSha256} from '../../tools/m4/simple_web_test_list.mjs';
import {bindSimpleWebFiles} from '../../tools/m4/simple_web_bundle.mjs';

export const digest=x=>createHash('sha256').update(x).digest('hex');
export const safe=value=>Object.fromEntries(SECURITY_CASES.map(k=>[k,value]));
export const syntaxProbe=(text,kind)=>{
  if(kind==='module')return true;
  try{new vm.Script(text);return true;}catch{return false;}
};
export function request(files,testList){
  const bound=bindSimpleWebFiles(files,'test');
  return {...bound,testList,binding:{attemptId:'a'.repeat(32),candidateSha256:bound.files.candidateSha256,
    archiveSha256:bound.files.archiveSha256,evaluatorSha256:digest('evaluator'),adapterSha256:digest('adapter'),
    policySha256:digest('policy'),testListSha256:testListSha256(testList)}};
}
