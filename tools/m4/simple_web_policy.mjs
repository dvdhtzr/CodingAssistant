// The container settings for simple web projects. They are the settings that were already approved for the
// calculator sample; only the names of the policy and of the test contract differ. Limits belong to a
// project type, so another type can get its own later without changing this one.
import {createHash} from 'node:crypto';
import {preparePilotPolicy} from './static_web_pilot_policy.mjs';
import {TEST_LIST_CONTRACT} from './simple_web_test_list.mjs';

const LABEL='codingassistant.pilot-policy';
const sha=x=>createHash('sha256').update(x).digest('hex');
export function prepareSimpleWebPolicy(imageMetadata,adapterSha256,evaluatorSha256){
  const base=preparePilotPolicy(imageMetadata,adapterSha256,evaluatorSha256);
  const descriptor=Object.freeze({...base.descriptor,policyId:'static-web-simple-windows-qualification-v1',
    contractId:TEST_LIST_CONTRACT,projectType:'simple-web',maxFiles:12,maxFileBytes:65536,maxTotalBytes:160000});
  const policySha256=sha(JSON.stringify(descriptor));
  return Object.freeze({descriptor,policySha256,
    identity:attemptId=>Object.freeze({...base.identity(attemptId),policySha256}),
    createArgs(attemptId){
      const from=LABEL+'='+base.policySha256,args=base.createArgs(attemptId);
      if(args.filter(a=>a===from).length!==1)throw Error('PILOT_POLICY_INVALID');
      return args.map(a=>a===from?LABEL+'='+policySha256:a);
    },
    // The existing audit checks every setting. Only our own label is translated for it first.
    audit(attemptId,containerId,inspect){
      if(inspect?.Config?.Labels?.[LABEL]!==policySha256)throw Error('PILOT_CONTAINER_IDENTITY_MISMATCH');
      const labels={...inspect.Config.Labels,[LABEL]:base.policySha256};
      return Object.freeze({...base.audit(attemptId,containerId,{...inspect,Config:{...inspect.Config,Labels:labels}}),policySha256});
    }});
}
