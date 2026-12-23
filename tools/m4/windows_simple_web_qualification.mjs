#!/usr/bin/env node
// Checks that any simple web project could be tested in Docker, using hand-written samples only.
// It takes no project, file or test list from outside, and gives no permission to run generated code.
import path from 'node:path';
import {fileURLToPath} from 'node:url';
import {randomBytes} from 'node:crypto';
import {pinnedDispatchDocker} from './windows_pinned_dispatch_qualification.mjs';
import {pilotHostTools,pilotLocalRoot} from './windows_pilot_lifecycle_qualification.mjs';
import {readLocalImage} from './static_web_evaluation_host_bridge.mjs';
import {writePrivateEvidence} from './windows_docker_qualification.mjs';
import {simpleWebBundle,simpleWebTransport} from './simple_web_bundle.mjs';
import {prepareSimpleWebPolicy} from './simple_web_policy.mjs';
import {attachContainer,runInContainer,reasonOf} from './simple_web_container.mjs';
import {SAMPLES,SAMPLE_TESTS,sampleFiles,sampleMatches} from './simple_web_samples.mjs';

const fail=code=>{throw Error(code);};
export async function qualifySimpleWebSample({sample,platform=process.platform,env=process.env,docker,attach,root,
  attemptId=randomBytes(16).toString('hex'),signal}){
  if(platform!=='win32'||env.DOCKER_HOST||env.DOCKER_CONTEXT)fail('PILOT_LOCAL_WINDOWS_ONLY');
  if(!Object.hasOwn(SAMPLES,sample))fail('PILOT_FIXED_CONTROL_REQUIRED');
  docker??=pinnedDispatchDocker(env);root??=pilotLocalRoot(env);
  attach??=(id,source,token)=>attachContainer(env.CA_PILOT_DOCKER_EXE,id,source,env,token);
  const engineId=pilotHostTools(docker).engine(),image=readLocalImage({platform,env,docker}),bundle=simpleWebBundle();
  const policy=prepareSimpleWebPolicy(image,bundle.adapterSha256,bundle.evaluatorSha256);
  const transport=simpleWebTransport({bundle,files:sampleFiles(sample),origin:'hand-written-sample:'+sample,
    testList:SAMPLE_TESTS,policySha256:policy.policySha256,attemptId});
  const result=await runInContainer({transport,policy,root,engineId,docker,attach,signal});
  return {...result,sample,asExpected:!result.reason&&!result.cleanupDebt&&result.containerRemoved&&sampleMatches(sample,result.report)};
}
export async function main(argv=process.argv.slice(2),qualify=qualifySimpleWebSample){
  if(argv.length===0){console.log('SIMPLE_WEB_SAMPLES: NOT_RUN');return 0;}
  if(argv.length!==1||argv[0]!=='--run'){console.error('Only --run is supported');return 2;}
  const evidence={schemaVersion:1,stage:'simple-web-samples',status:'BLOCKED',recordedAtUtc:new Date().toISOString(),samples:{},
    generatedSourceExecuted:false,generatedCodeExecutionEnabled:false,runtimeQualified:false,generatedArtifactVerified:false,reason:null};
  try{
    if(Object.keys(process.env).some(k=>/^NODE_|^OPENSSL_(CONF|MODULES)$/i.test(k)&&process.env[k]))
      fail('PILOT_DISPATCH_ENVIRONMENT_OVERRIDE');
    for(const sample of Object.keys(SAMPLES)){
      const result=evidence.samples[sample]=await qualify({sample});
      console.log('  '+sample+': '+result.status+(result.report?.results.length?' '+result.report.passed+'/'+result.report.required:'')+
        '; container removed: '+result.containerRemoved+'; as expected: '+result.asExpected);
      if(!result.asExpected)fail(result.reason??'SIMPLE_WEB_SAMPLE_UNEXPECTED');
    }
    evidence.status='SIMPLE_WEB_SAMPLES_PASS';
  }catch(e){evidence.reason=reasonOf(e);}
  console.log('WINDOWS_'+evidence.status);
  if(evidence.reason)console.log('  blocker: '+evidence.reason);
  console.log('  generated source: NOT_AUTHORIZED; Static Web runtime: UNQUALIFIED');
  console.log('Evidence: '+writePrivateEvidence(evidence));
  return evidence.reason?2:0;
}
if(process.argv[1]&&path.resolve(process.argv[1])===fileURLToPath(import.meta.url))process.exitCode=await main();
