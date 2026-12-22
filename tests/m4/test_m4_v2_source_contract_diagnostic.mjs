// No candidate source is evaluated. All control fixtures are inert text.
import assert from 'node:assert/strict';
import fs from 'node:fs';
import {criteria,diagnoseSourcePackage,prepareCohort,sha} from '../../tools/m4/v2_source_contract_diagnostic.mjs';

const html=body=>'<!doctype html><html><head><title>Fixture</title></head><body>'+body+'<script src="app.js" defer></script></body></html>';
const markup='<output id="display">0</output><button>2</button><button>3</button>'+
  '<button aria-label="Add">+</button><button aria-label="Equals">=</button>'+
  '<button>Clear</button><button>Back recall</button><button>History</button>'+
  '<section aria-label="Calculation history"></section>';
function fixture(body=markup,js='throw new Error("MUST_NOT_RUN");'){
  const sourceFiles=[{path:'app.js',content:js},{path:'index.html',content:html(body)}]
    .map(f=>({...f,sha256:sha(f.content)}));
  return {sourceFiles,scope:{sourceFingerprint:sha(sourceFiles.map(f=>f.path+'\t'+f.sha256).join('\n'))}};
}
const diagnose=(body,js)=>{
  const p=fixture(body,js);
  return diagnoseSourcePackage(p,p.scope.sourceFingerprint);
};
const codes=r=>r.findings.map(f=>f.code);
const clean=diagnose();
assert.equal(clean.disposition,'NO_KNOWN_SOURCE_CONTRACT_VIOLATIONS');
assert.equal(clean.findings.length,0);
assert.equal(clean.generatedSourceExecuted,false);
assert.equal(clean.executionEnabled,false);
assert.equal(clean.runtimeQualified,false);
assert.equal(clean.productAccepted,false);
assert.equal(clean.coverageApproved,false);
assert.equal(clean.criterionDiagnostics.length,7);
assert.ok(clean.criterionDiagnostics.every(c=>c.verification==='NOT_VERIFIED'));
assert.deepEqual(clean.criterionDiagnostics.map(c=>c.id),Object.keys(criteria));
// Detect drift from the independently authored original criterion text.
// The fixture file holds the text once the finished campaign tests are in their own project; before that, the test does.
const authored=['Fixtures/VerificationScopeFixtures.cs','ActualBehavioralQualificationTests.cs']
  .map(file=>new URL('../../tests/CodingAssistant.Host.Tests/'+file,import.meta.url)).filter(file=>fs.existsSync(file));
assert.ok(authored.length>0);
const original=authored.map(file=>fs.readFileSync(file,'utf8')).join('\n');
for(const text of Object.values(criteria))assert.ok(original.includes('"'+text+'"'),text);

const wrongNative=diagnose(markup.replace('<output id="display">0</output>','<div id="display" role="output">0</div>')
  .replace('<section aria-label="Calculation history"></section>','<div aria-label="Calculation history"></div>')
  .replace('<button>Back recall</button>','<button>Back</button>'));
assert.equal(wrongNative.buildPreflight.passed,true);
assert.equal(wrongNative.disposition,'SOURCE_CONTRACT_VIOLATIONS');
assert.deepEqual(codes(wrongNative),['NATIVE_DISPLAY_OUTPUT_REQUIRED','NATIVE_HISTORY_SECTION_REQUIRED','REQUIRED_BUTTON_NAME_BACK_RECALL']);
assert.ok(wrongNative.criterionDiagnostics.find(c=>c.id==='history:1').findings.includes('REQUIRED_BUTTON_NAME_BACK_RECALL'));
assert.ok(wrongNative.criterionDiagnostics.every(c=>c.verification==='NOT_VERIFIED'));

const commented=diagnose(markup.replace('<output id="display">0</output>','<!-- <output id="display">0</output> -->'));
assert.ok(codes(commented).includes('NATIVE_DISPLAY_OUTPUT_REQUIRED'));
const raw=diagnose(markup.replace('<output id="display">0</output>','<style>/* <output id="display">0</output> */</style>'));
assert.ok(codes(raw).includes('NATIVE_DISPLAY_OUTPUT_REQUIRED'));
const initial=diagnose(markup.replace('id="display">0','id="display">8'));
assert.ok(codes(initial).includes('DISPLAY_INITIAL_ZERO_REQUIRED'));
const ambiguous=diagnose(markup.replace('<button>Back recall</button>','<button><span>Back recall</span></button>'));
assert.equal(ambiguous.disposition,'SOURCE_REVIEW_REQUIRED');
assert.equal(ambiguous.findings[0].severity,'review');
const missing=diagnose(markup.replace('<button>3</button>',''));
assert.ok(codes(missing).includes('REQUIRED_BUTTON_NAME_3'));

const route=diagnose(markup.replace('aria-label="Add"','id="buttonAdd" aria-label="Add"')
  .replace('aria-label="Equals"','id="buttonEquals" aria-label="Equals"'),
  "function handleInput(value){if(value==='Clear'){lastCalculation=null;}else if(['+','-','*','/'].includes(value)){}else if(value==='='){}}\n"+
  "const action=button.id.replace('button','');handleInput(action);const key=event.key;if(key==='Backspace'){handleInput('Back');}");
assert.equal(route.disposition,'SOURCE_REVIEW_REQUIRED');
assert.deepEqual(codes(route),['LITERAL_BUTTON_ACTION_ROUTE_REVIEW','CLEAR_RECALL_STATE_REVIEW','BACKSPACE_RECALL_ROUTE_REVIEW']);
assert.ok(route.findings.every(f=>f.severity==='review'));
// Intentional negative-history control: same source contract, no claim about persistence.
// No static absence/presence of localStorage can substitute for the browser oracle.
const positiveControl=diagnose(markup,'const history=[];localStorage.setItem("history","[]");');
const negativeControl=diagnose(markup,'const history=[];');
assert.equal(positiveControl.disposition,clean.disposition);
assert.equal(negativeControl.disposition,clean.disposition);
assert.deepEqual(positiveControl.criterionDiagnostics,negativeControl.criterionDiagnostics);
const buildRejected=diagnose(markup,'return 1;');
assert.equal(buildRejected.disposition,'SOURCE_CONTRACT_VIOLATIONS');
assert.deepEqual(codes(buildRejected),['BUILD_PREFLIGHT_REJECTED']);
const changed=fixture();
changed.sourceFiles[0].content='const x=1;';
assert.throws(()=>diagnoseSourcePackage(changed,changed.scope.sourceFingerprint));
const intact=fixture();
assert.throws(()=>diagnoseSourcePackage(intact,'0'.repeat(64)));
assert.throws(()=>prepareCohort({},'0'.repeat(64),'1'.repeat(40)));
assert.throws(()=>prepareCohort(null,'0'.repeat(64),'1'.repeat(40)));
console.log('V8_SOURCE_CONTRACT_DIAGNOSTIC_CONTROLS_PASS');
