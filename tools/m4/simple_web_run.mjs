// One complete check of a simple web project, inside the container: safety first, then the files,
// then the approved tests. The project's files stay text here; only the browser ever runs them.
import {createCandidateAssets} from './static_web_candidate_assets.mjs';
import {openCandidateAssetServer} from './static_web_candidate_server.mjs';
import {SECURITY_CASES} from './windows_aet8_trusted_guest.mjs';
import {checkTestList,testListSha256} from './simple_web_test_list.mjs';
import {inspectSimpleWebFiles} from './simple_web_page_check.mjs';
import {createSimpleWebDriver} from './simple_web_driver.mjs';
import {runTestList} from './simple_web_test_runner.mjs';
import {emptyReport,parseSimpleWebReport} from './simple_web_report.mjs';

// Addresses may end in "?..." and "/" means the first page, as on any ordinary web server.
const ordinaryAddresses=assets=>Object.freeze({entryPath:assets.entryPath,resolve(method,target){
  const file=typeof target==='string'?target.split('?',1)[0]:target;
  return assets.resolve(method,file==='/'?assets.entryPath:file);
}});
export async function runSimpleWeb({payloadJson,files,binding,testList},{securityProbe,sandboxProbe,syntaxProbe,
  openServer=openCandidateAssetServer,createDriver=createSimpleWebDriver,progress=()=>{}}){
  const list=checkTestList(testList);
  if(testListSha256(list)!==binding.testListSha256||files.candidateSha256!==binding.candidateSha256||
    files.archiveSha256!==binding.archiveSha256)throw Error('SIMPLE_WEB_BINDING_CHANGED');
  const report=emptyReport(binding),{checks}=report;
  let server,driver,assets;
  try{
    progress('SECURITY');
    report.security=await securityProbe();
    if(SECURITY_CASES.every(k=>report.security[k]===true)){
      progress('BUILD');
      try{assets=createCandidateAssets(payloadJson,files);checks.files_match=true;}catch{checks.files_match=false;}
      if(assets){
        report.problems=inspectSimpleWebFiles(JSON.parse(payloadJson).files,syntaxProbe);
        if(report.problems.length===0){
          progress('SANDBOX');
          checks.browser_protected=await sandboxProbe()===true;
          if(checks.browser_protected){
            progress('TESTS');
            server=await openServer(ordinaryAddresses(assets));
            driver=await createDriver(server.origin,new Set(files.files.map(f=>f.path).filter(p=>p.endsWith('.html'))));
            await runTestList(()=>driver.openFresh(),list,result=>report.results.push(result));
          }
        }
      }
    }
  }catch{
    // The check itself failed. Too few results already makes this run unusable, so no detail is kept.
  }finally{
    if(driver)try{await driver.close();checks.browser_closed=true;}catch{checks.browser_closed=false;}
    if(server)try{await server.close();checks.server_closed=true;}catch{checks.server_closed=false;}
    if(assets)try{checks.files_unchanged=createCandidateAssets(payloadJson,files).sourceFingerprint===assets.sourceFingerprint;}
    catch{checks.files_unchanged=false;}
  }
  const raw=JSON.stringify(report);
  return Object.freeze({raw,report:parseSimpleWebReport(raw,binding,list)});
}
