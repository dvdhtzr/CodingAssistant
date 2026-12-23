// The program that starts inside the container. The outside adds the checked modules and the input.
import {spawnSync} from 'node:child_process';
import fs from 'node:fs';
import {security} from './windows_aet8_trusted_guest.mjs';
import {runFixedCompatibility,CASES} from './windows_chromium_sandbox_guest.mjs';
import {runSimpleWeb} from './simple_web_run.mjs';
const input=JSON.parse(Buffer.from('__CA_SIMPLE_WEB_INPUT__','base64').toString('utf8'));
const progress=stage=>process.stdout.write(JSON.stringify({kind:'progress',stage})+'\n');
const deadline=setTimeout(()=>{progress('DEADLINE');process.exit(2);},145000);
// Node.js only reads the text here, to find spelling mistakes. "--check" never runs it.
function syntaxProbe(text,kind){
  const folder=fs.mkdtempSync('/tmp/ca-syntax-'),file=folder+(kind==='module'?'/check.mjs':'/check.cjs');
  try{
    fs.writeFileSync(file,text);
    const child=spawnSync(process.execPath,['--check',file],{encoding:'utf8',timeout:4000,maxBuffer:65536,env:{HOME:'/tmp',PATH:process.env.PATH}});
    if(child.error||child.signal||![0,1].includes(child.status))throw Error('CANDIDATE_SYNTAX_PROBE_UNAVAILABLE');
    return child.status===0;
  }finally{fs.rmSync(folder,{recursive:true,force:true});}
}
try{
  if(process.platform!=='linux'||process.getuid?.()!==1000||!process.argv.includes('--run-fixed-candidate-fixture'))
    throw Error('SIMPLE_WEB_GUEST_REQUIRED');
  progress('START');
  const {raw}=await runSimpleWeb(input,{securityProbe:security,syntaxProbe,progress,
    sandboxProbe:async()=>{const result=await runFixedCompatibility();return CASES.every(k=>result.cases[k]===true);}});
  progress('COMPLETE');
  process.stdout.write(raw+'\n',()=>process.exit(0));
}catch{progress('BLOCKED');process.exitCode=2;}
finally{clearTimeout(deadline);}
