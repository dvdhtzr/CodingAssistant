// No Docker, model inference, candidate execution or actual grant.
import assert from 'node:assert/strict';
import fs from 'node:fs';
import {spawn,spawnSync} from 'node:child_process';
import net from 'node:net';
import {randomBytes} from 'node:crypto';
import {fileURLToPath} from 'node:url';
const oldPath=fileURLToPath(new URL('../../tools/m4/static_web_candidate_dispatch.mjs',import.meta.url));
const newPath=fileURLToPath(new URL('../../tools/m4/v2_qualification_dispatch_bridge.mjs',import.meta.url));
const old=fs.readFileSync(oldPath,'utf8').replace(/\r\n/g,'\n');
const bridge=fs.readFileSync(newPath,'utf8').replace(/\r\n/g,'\n');
const frozen=old.slice(old.indexOf('function requireBinary('),old.indexOf('// Frozen controls exercise')).trimEnd();
assert.ok(frozen.length>5000);
assert.equal(bridge.split('// BEGIN FROZEN LIFECYCLE COPY\n')[1].split('\n// END FROZEN LIFECYCLE COPY')[0],frozen);
assert.ok(!/\bexport\s+(?:async\s+)?function\b/.test(bridge));
// The bridge refuses any NODE_* setting, and node --test adds NODE_TEST_CONTEXT.
// Without this, every child is blocked before it reaches the check under test.
const env=Object.fromEntries(Object.entries(process.env).filter(([k])=>!/^NODE_/i.test(k)));
const run=(args,input='')=>spawnSync(process.execPath,[newPath,...args],{input,env,encoding:'utf8',timeout:10000,windowsHide:true,shell:false});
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
// Real Windows named-pipe protocol controls. Only a random challenge is
// delivered; the executable envelope and Docker lifecycle are never invoked.
async function handshake(control){
  const name='CodingAssistant-Qualification-'+randomBytes(16).toString('hex');
  const address='\\\\.\\pipe\\'+name;
  const challenge=randomBytes(32).toString('hex');
  let child,socket,timer;
  const server=net.createServer();
  try{
    await new Promise((resolve,reject)=>{
      server.once('error',reject);
      server.listen(address,resolve);
    });
    const connection=new Promise(resolve=>server.once('connection',resolve));
    child=spawn(process.execPath,[newPath,'--stdin'],{env,stdio:['pipe','pipe','pipe'],windowsHide:true,shell:false});
    const stdout=[],stderr=[];
    child.stdout.on('data',chunk=>stdout.push(chunk));
    child.stderr.on('data',chunk=>stderr.push(chunk));
    const exited=new Promise((resolve,reject)=>{
      child.once('error',reject);
      child.once('close',resolve);
    });
    child.stdin.end(JSON.stringify({operation:'connect-qualification-owner',pipeName:name}));
    const timeout=new Promise((_,reject)=>{timer=setTimeout(()=>reject(Error('handshake control timeout')),15000);});
    socket=await Promise.race([connection,timeout]);
    const acknowledgement=new Promise((resolve,reject)=>{
      socket.once('data',resolve);
      socket.once('error',reject);
      socket.once('end',()=>reject(Error('premature child EOF')));
    });
    const payload=Buffer.from(JSON.stringify({operation:'probe-qualification-owner',challenge}));
    const header=Buffer.alloc(4);header.writeUInt32BE(payload.length);
    socket.write(header.subarray(0,2));
    socket.write(header.subarray(2));
    socket.write(payload.subarray(0,7));
    socket.write(payload.subarray(7));
    assert.deepEqual(await Promise.race([acknowledgement,timeout]),Buffer.from([1]));
    if(control==='early-close')socket.destroy();
    else socket.write(Buffer.from(control==='wrong-confirmation'?[3]:[2]));
    const code=await Promise.race([exited,timeout]);
    assert.equal(Buffer.concat(stderr).length,0);
    const response=JSON.parse(Buffer.concat(stdout).toString('utf8'));
    if(control==='valid'){
      assert.equal(code,0);
      assert.deepEqual(response,{status:'QUALIFICATION_OWNER_HANDOFF_PROBED',challenge,executionEnabled:false});
    }else{
      assert.equal(code,2);
      assert.equal(response.status,'BLOCKED');
      assert.equal(response.executionEnabled,false);
      if(control==='wrong-confirmation')assert.equal(response.reason,'QUALIFICATION_OWNER_HANDOFF_CONFIRMATION_INVALID');
      else assert.match(response.reason,/^QUALIFICATION_OWNER_HANDOFF_(PREMATURE_(CLOSE|END)|IO_FAILED|ACK_FAILED)$/);
    }
  }finally{
    clearTimeout(timer);
    socket?.destroy();
    child?.kill();
    await new Promise(resolve=>server.close(resolve));
  }
}
if(process.platform==='win32'){
  for(let i=0;i<12;i++)await handshake('valid');
  await handshake('early-close');
  await handshake('wrong-confirmation');
  console.log('V2_QUALIFICATION_HANDOFF_PROTOCOL_PASS');
}
console.log('V2_QUALIFICATION_BRIDGE_STATIC_PASS');
