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

// Three at a time: every test opens its own browser.
describe('simple web samples in a real browser',{skip:!browser&&'Chromium is not installed',concurrency:3},()=>{
  for(const name of Object.keys(SAMPLES))
    test(name,async()=>{
      const {report}=await run(sampleFiles(name));
      assert.ok(sampleMatches(name,report),JSON.stringify(report,null,1));
    });
});
