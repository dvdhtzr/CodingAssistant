// Inert synthetic fixtures only. No browser, Docker, model, or candidate execution.
import assert from 'node:assert/strict';
import {createHash} from 'node:crypto';
import {inspectSourcePackage} from '../../tools/m4/v2_candidate_source_preflight.mjs';
const sha=x=>createHash('sha256').update(x).digest('hex');
const html=body=>'<!doctype html><html><head><title>Fixture</title></head><body>'+body+'</body></html>';
const fixture=rows=>{
  const sourceFiles=rows.map(([path,content])=>({path,content,sha256:sha(content)}));
  const sourceFingerprint=sha([...sourceFiles].sort((a,b)=>a.path.toUpperCase()<b.path.toUpperCase()?-1:1)
    .map(f=>f.path+'\t'+f.sha256).join('\n'));
  return {sourceFiles,scope:{sourceFingerprint}};
};
const inspect=rows=>{const pkg=fixture(rows);return inspectSourcePackage(pkg,pkg.scope.sourceFingerprint);};
const linked=html('<script src="app.js"></script>');
// A thrown exception here would prove an accidental evaluation; syntax compilation must not execute it.
const valid=inspect([['index.html',linked],['app.js','throw new Error("MUST_NOT_RUN");']]);
assert.equal(valid.passed,true);
assert.equal(valid.generatedSourceExecuted,false);
assert.equal(valid.executionEnabled,false);
for(const rows of [
  [['index.html',html('<script>const x=1;</script>')]],
  [['index.html',html('<button onclick="f()">2</button><script src="app.js"></script>')],['app.js','function f(){}']],
  [['index.html',html('<div style="display:none"></div><script src="app.js"></script>')],['app.js','']],
  [['index.html',linked]],
  [['index.html',linked],['app.js','const x=1;'],['unused.css','body{}']],
  [['index.html',linked],['app.js','const x=1;'],['assets.json','{bad']],
]){
  // Use nonempty valid JS for the inline-style negative.
  for(const row of rows)if(row[1]==='')row[1]='const x=1;';
  const result=inspect(rows);
  assert.equal(result.passed,false);
  assert.equal(result.localAssetsLinked,false);
}
const syntax=inspect([['index.html',linked],['app.js','return 1;']]);
assert.equal(syntax.javascriptSyntax,false);
assert.equal(syntax.localAssetsLinked,true);
const dynamic=inspect([['index.html',linked],['app.js','const x=eval("1+1");']]);
assert.equal(dynamic.localAssetsLinked,true);
assert.equal(dynamic.prohibitedDynamicCode,true);
assert.equal(dynamic.passed,false);
const missingApp=inspect([['index.html',html('<script src="other.js"></script>')],['other.js','const x=1;']]);
assert.equal(missingApp.localAssetsLinked,true);
assert.equal(missingApp.requiredAppAsset,false);
assert.equal(missingApp.passed,false);
const tampered=fixture([['index.html',linked],['app.js','const x=1;']]);
tampered.sourceFiles[1].content='const x=2;';
assert.throws(()=>inspectSourcePackage(tampered,tampered.scope.sourceFingerprint));
const validPackage=fixture([['index.html',linked],['app.js','const x=1;']]);
assert.throws(()=>inspectSourcePackage(validPackage,'0'.repeat(64)));
const collision=fixture([['index.html',linked],['app.js','const x=1;'],['APP.js','const x=2;']]);
assert.throws(()=>inspectSourcePackage(collision,collision.scope.sourceFingerprint));
const traversal=fixture([['index.html',linked],['../app.js','const x=1;']]);
assert.throws(()=>inspectSourcePackage(traversal,traversal.scope.sourceFingerprint));
console.log('V8_CANDIDATE_SOURCE_PREFLIGHT_CONTROLS_PASS');
