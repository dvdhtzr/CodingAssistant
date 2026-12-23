// Carries out an approved test list. CodingAssistant's own code decides whether a test passes:
// the project under test can only be used and looked at.
import {PageFailure} from './simple_web_driver.mjs';

// openSession() must give a new browser for every test. onResult is called once for each test, in order.
export async function runTestList(openSession,list,onResult){
  for(const test of list.tests){
    const session=await openSession();
    let result={id:test.id,passed:true,step:null,reason:null,seen:''};
    try{
      let page=session.page;
      for(const [index,step] of test.steps.entries()){
        try{
          if(step.action==='restart')page=await session.restart();
          else await page.run(step);
        }catch(e){
          if(!(e instanceof PageFailure))throw e;
          result={id:test.id,passed:false,step:index+1,reason:e.message,seen:e.seen};
          break;
        }
      }
    }finally{await session.close();}
    onResult(Object.freeze(result));
  }
}
