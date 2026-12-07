// No Docker, model inference, candidate execution or actual grant.
import assert from 'node:assert/strict';
import fs from 'node:fs';
import {spawnSync} from 'node:child_process';
import {fileURLToPath} from 'node:url';
const oldPath=fileURLToPath(new URL('../../tools/m4/static_web_candidate_dispatch.mjs',import.meta.url));
const newPath=fileURLToPath(new URL('../../tools/m4/v2_qualification_dispatch_bridge.mjs',import.meta.url));
const old=fs.readFileSync(oldPath,'utf8').replace(/\r\n/g,'\n');
const bridge=fs.readFileSync(newPath,'utf8').replace(/\r\n/g,'\n');
const frozen=old.slice(old.indexOf('function requireBinary('),old.indexOf('// Frozen controls exercise')).trimEnd();
assert.ok(frozen.length>5000);
assert.equal(bridge.split('// BEGIN FROZEN LIFECYCLE COPY\n')[1].split('\n// END FROZEN LIFECYCLE COPY')[0],frozen);
assert.ok(!/\bexport\s+(?:async\s+)?function\b/.test(bridge));
const run=(args,input='')=>spawnSync(process.execPath,[newPath,...args],{input,encoding:'utf8',timeout:10000,windowsHide:true,shell:false});
const idle=run([]);
assert.equal(idle.status,0);
assert.equal(idle.stdout.trim(),'V2_QUALIFICATION_DISPATCH NOT_RUN');
for(const input of [
  JSON.stringify({operation:'execute-qualification-only',executionPlanSha256:'a'.repeat(64),claimReceiptSha256:'b'.repeat(64)}),
  JSON.stringify({operation:'probe-qualification-owner',challenge:'a'.repeat(64)}),
  JSON.stringify({operation:'connect-qualification-owner',pipeName:'not-a-private-owner-pipe'}),
  JSON.stringify({operation:'connect-qualification-owner',pipeName:'CodingAssistant-Qualification-'+'a'.repeat(32),request:{}}),
  'x'.repeat(257),
]){
  const result=run(['--stdin'],input);
  assert.equal(result.status,2);
  assert.equal(JSON.parse(result.stdout).status,'BLOCKED');
  assert.equal(JSON.parse(result.stdout).executionEnabled,false);
}
console.log('V2_QUALIFICATION_BRIDGE_STATIC_PASS');
