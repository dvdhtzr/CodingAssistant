// Built product, actual loopback Host and isolated persisted fixture records; no intercepted API responses.
import assert from 'node:assert/strict';
import { writeFile, readFile } from 'node:fs/promises';
import { createHash } from 'node:crypto';
import { dirname, join } from 'node:path';
import { chromium } from 'playwright';

const [base, reportPath] = process.argv.slice(2);
assert.match(base, /^http:\/\/127\.0\.0\.1:\d+$/);
const fixtureToken = process.env.CA_V9_FIXTURE_TOKEN;
assert.match(fixtureToken, /^[a-f0-9]{64}$/);
const browser = await chromium.launch();
const context = await browser.newContext({ viewport: {width: 1440, height: 900}, reducedMotion: 'reduce', acceptDownloads: true });
const page = await context.newPage();
page.setDefaultTimeout(30_000);
const report = {classification:'MODEL_FREE_REAL_HOST_V9_PRODUCT', passed:false, generatedSourceExecuted:false, executionEnabled:false};
const requests = [];
const errors = [];
page.on('pageerror', error => errors.push(error.name));
page.on('request', request => {
  const url = new URL(request.url());
  if (url.pathname.startsWith('/api/')) requests.push({method:request.method(),path:url.pathname,queryToken:url.searchParams.has('access_token')});
});
const main = page.getByRole('main',{name:'Project workroom'});
const button = (name, scope=main) => scope.getByRole('button',{name,exact:true});
const nav = name => page.getByRole('navigation',{name:'Project workspace'}).getByRole('button',{name,exact:true});
const projects = page.getByRole('navigation',{name:'Saved projects'});
async function connect() {
  const manual=page.getByLabel('Configured owner token');
  await Promise.race([page.getByRole('button',{name:/New project/}).waitFor(),manual.waitFor()]);
  if(await manual.isVisible()){
    await manual.fill(fixtureToken);
    await page.getByRole('button',{name:'Connect',exact:true}).click();
  }
  await projects.waitFor();
}
async function create(title,objective){
  await page.getByRole('button',{name:/New project/}).click();
  await page.getByLabel('Project objective').fill(objective);
  await page.getByLabel(/Project name/).fill(title);
  await button('Create project').click();
  await main.getByRole('heading',{name:title,exact:true}).waitFor();
  const id=new URLSearchParams(new URL(page.url()).hash.slice(1)).get('project');
  assert.match(id,/^[a-f0-9]{32}$/);
  return id;
}
async function get(path, expected=200){
  const response=await context.request.get(base+path,{headers:{Authorization:'Bearer '+fixtureToken}});
  assert.equal(response.status(),expected,path);
  return expected===200?response.json():null;
}
async function noOverflow(){
  assert.equal(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth+1),true);
}
async function readUntil(path, predicate){
  for(let i=0;i<120;i++){
    const value=await get(path);
    if(predicate(value))return value;
    await new Promise(resolve=>setTimeout(resolve,250));
  }
  throw Error('Timed out waiting for persisted state: '+path);
}
try{
  await page.goto(base+'/');
  await connect();
  const a=await create('V9 Browser Notes','Build a small static notes page for one owner.');
  const b=await create('V9 Browser Isolation','Separate fixture objective, never in Notes.');
  assert.notEqual(a,b);
  report.projectId=a;report.deletedProjectId=b;
  await projects.getByRole('button',{name:'V9 Browser Notes',exact:true}).click();
  await main.getByRole('heading',{name:'V9 Browser Notes',exact:true}).waitFor();
  assert.equal(await main.getByText('Separate fixture objective, never in Notes.',{exact:true}).count(),0);
  await page.reload();await connect();
  await main.getByRole('heading',{name:'V9 Browser Notes',exact:true}).waitFor();
  assert.equal((await get('/api/projects/'+a)).objective,'Build a small static notes page for one owner.');
  report.projectIsolation=true;
  const url='/api/projects/'+a;
  await nav('Conversation').click();
  await button('Begin discovery').click();
  const composer=main.locator('.answer-composer');
  await composer.waitFor();
  await composer.getByLabel('First option',{exact:true}).check();
  await composer.locator('textarea').fill('Just me, on my laptop.');
  await nav('Activity').click();await nav('Conversation').click();
  assert.equal(await composer.locator('textarea').inputValue(),'Just me, on my laptop.');
  await button('Send answer').click();
  await button('Draft specification').click();
  const drafted=await readUntil(url+'/interview',v=>v.specification?.status==='Draft');
  await main.getByText('Exact specification binding',{exact:true}).click();
  await main.getByText(drafted.specification.sha256,{exact:true}).waitFor();
  report.specificationSha256=drafted.specification.sha256;
  await button('Review approval').click();
  await button('Approve specification').click();
  await button('Continue to architecture').click();
  assert.equal((await get(url+'/interview')).specification.status,'Approved');
  report.discoveryAndSpecification=true;
  for(const topic of ['technology-stack','architecture-style']){
    const card=main.locator('#review-'+topic);
    await button('Request recommendation',card).click();
    const proposed=await readUntil(url+'/architecture-decisions',v=>v.decisions?.some(d=>d.topic===topic&&d.status==='Proposed'));
    const exact=proposed.decisions.find(d=>d.topic===topic);
    await card.getByText('Exact proposal binding',{exact:true}).click();
    await card.getByText(exact.proposalSha256,{exact:true}).waitFor();
    await button('Review selected choice',card).click();
    await button('Approve architecture choice',card).click();
    await card.getByText('Approved choice',{exact:false}).waitFor();
  }
  await button('Generate implementation plan').click();
  const proposedPlan=await readUntil(url+'/implementation-plan',v=>v.plan?.status==='Proposed');
  await main.getByText('Exact plan binding',{exact:true}).click();
  await main.getByText('Plan: '+proposedPlan.plan.planSha256,{exact:true}).waitFor();
  await button('Review plan approval').click();
  await button('Approve implementation plan').click();
  await button('Continue to engineering').click();
  const plan=(await get(url+'/implementation-plan')).plan;
  assert.equal(plan.status,'Approved');
  report.planSha256=plan.planSha256;report.approvedPlanning=true;
  await button('Start source-only engineering').click();
  await button('Confirm start').click();
  const saved=await readUntil(url+'/engineering-runs/latest',v=>v.snapshot?.run?.state==='Generated');
  report.runId=saved.snapshot.run.id;
  const file=saved.snapshot.files.find(x=>x.path==='index.html');
  assert.ok(file);report.fileSha256=file.sha256;
  assert.equal(createHash('sha256').update(file.content,'utf8').digest('hex'),file.sha256);
  await main.getByRole('heading',{name:'Latest run · Generated',exact:true}).waitFor();
  await button('Freeze displayed run').click();
  await button('Return to live readback').click();
  await button('Inspect source and quality').click();
  await main.locator('.source-code').waitFor();
  assert.equal(await main.locator('.source-code').textContent(),file.content);
  assert.equal(await main.locator('.source-code script,.source-code iframe').count(),0);
  await main.getByText('Explore Code Atlas and retained graph checkpoints',{exact:true}).click();
  await main.getByRole('heading',{name:'Code Atlas',exact:true}).waitFor();
  await main.getByText('Committed source changes',{exact:true}).waitFor();
  const downloadPromise=page.waitForEvent('download');
  await button('Download source ZIP').click();
  const download=await downloadPromise;
  assert.match(download.suggestedFilename(),new RegExp(report.runId+'-source-unverified\\.zip$'));
  const zip=await readFile(await download.path());
  assert.equal(zip.subarray(0,4).toString('hex'),'504b0304');
  report.zipSha256=createHash('sha256').update(zip).digest('hex');
  await writeFile(join(dirname(reportPath),'v9-product-source.zip'),zip,{flag:'wx'});
  report.sourceAndAtlas=true;
  for(const kind of ['Lead','QA']){
    await button('Start independent '+kind+' review').click();
    await button('Confirm start').click();
    const review=await readUntil(url+'/'+kind.toLowerCase()+'-reviews/latest',v=>v.snapshot?.state==='Reviewed');
    report[kind.toLowerCase()+'ReviewId']=review.snapshot.id;
    const title=kind==='Lead'?'Lead Software Engineer':'QA Engineer';
    await main.getByRole('heading',{name:title+' · Reviewed',exact:true}).waitFor();
  }
  const delivery=await get(url+'/delivery-evidence');
  for(const key of ['verified','executionEnabled','productAccepted','deliveryAllowed'])assert.equal(delivery[key],false);
  await main.getByText('Product acceptance and delivery remain unavailable. Static evidence is not a successful build or functional test.',{exact:true}).waitFor();
  await page.locator('.team-role').last().waitFor();
  assert.equal(await page.locator('.team-role').count(),6);
  report.independentReviews=true;
  await nav('Activity').click();
  await main.getByRole('heading',{name:'Activity history',exact:true}).waitFor();
  await button('Inspect invocation history').click();
  await main.getByRole('button',{name:'Inspect saved observations',exact:true}).first().waitFor();
  await main.getByRole('button',{name:'Inspect saved observations',exact:true}).first().click();
  await main.getByRole('heading',{name:/Saved observations at watermark/}).waitFor();
  const link=main.getByRole('link',{name:/Open in Observatory/}).first();
  const href=await link.getAttribute('href');
  assert.match(href,new RegExp('^/observatory\\?project='+a+'&view=history&invocation=[a-f0-9]{32}$'));
  report.observatoryLink=href;
  const invocation=new URL(href,base).searchParams.get('invocation');
  const popupPromise=context.waitForEvent('page');
  await link.click();
  const observer=await popupPromise;
  try{
    await observer.getByRole('heading',{name:'Agent Observatory',exact:true}).waitFor();
    const selector=observer.getByRole('combobox',{name:'Project',exact:true});
    await observer.waitForFunction(id=>document.querySelector('[aria-labelledby="observatory-project-label"]')?.value===id,a);
    assert.equal(await selector.inputValue(),a);
    const history=observer.getByRole('region',{name:'Persistent invocation history'});
    assert.equal(await history.getByLabel('Invocation ID prefix').inputValue(),invocation);
    await history.getByRole('button',{name:'Read history',exact:true}).click();
    await history.getByRole('button',{name:new RegExp('^'+invocation)}).click();
    const detail=history.getByRole('region',{name:'Persisted invocation observations'});
    await detail.locator('.debug-step').first().click();
    assert.equal(await observer.getByRole('link',{name:'Return to project studio',exact:true}).getAttribute('href'),'/#project='+a+'&view=activity');
    report.exactObservatoryReadback=true;
  }finally{await observer.close();}

  assert.equal(await page.getByRole('navigation',{name:'Project workspace'}).getByRole('button',{name:/Knowledge/}).isDisabled(),true);
  assert.equal(await page.getByRole('navigation',{name:'Project workspace'}).getByRole('button',{name:/Capabilities \(MCP\)/}).isDisabled(),true);
  report.disabledFeatureGuards=true;
  await nav('Conversation').click();
  await noOverflow();
  await page.screenshot({path:join(dirname(reportPath),'v9-desktop.png')});
  await page.setViewportSize({width:390,height:844});
  await noOverflow();
  const control=page.getByRole('button',{name:/Switch to .* theme/});
  await control.focus();await page.keyboard.press('Enter');
  assert.equal(await control.evaluate(el=>el===document.activeElement),true);
  assert.equal(await page.evaluate(()=>matchMedia('(prefers-reduced-motion: reduce)').matches),true);
  await noOverflow();
  await page.screenshot({path:join(dirname(reportPath),'v9-narrow.png'),fullPage:true});
  report.keyboard=true;report.narrowLayout=true;report.reducedMotion=true;
  await page.setViewportSize({width:1440,height:900});
  await projects.getByRole('button',{name:'V9 Browser Isolation',exact:true}).click();
  await button('Delete project').click();await button('Cancel').click();
  await button('Delete project').click();await button('Confirm deletion').click();
  await main.getByRole('heading',{name:'Build software with your team.',exact:true}).waitFor();
  await get('/api/projects/'+b,404);
  await projects.getByRole('button',{name:'V9 Browser Notes',exact:true}).click();
  await nav('Source & quality').click();
  await main.locator('.source-code').waitFor();
  assert.equal(await main.locator('.source-code').textContent(),file.content);
  await page.getByRole('button',{name:'Reconnect',exact:true}).click();
  await connect();
  await main.locator('.source-code').waitFor();
  assert.equal(await main.locator('.source-code').textContent(),file.content);
  report.reconnected=true;
  const stored=await page.evaluate(()=>JSON.stringify([Object.entries(localStorage),Object.entries(sessionStorage),location.href]));
  assert.equal(stored.includes(fixtureToken),false);
  assert.equal(requests.some(r=>r.queryToken),false);
  assert.equal(requests.some(r=>r.path.startsWith('/api/')&&r.method!=='GET'&&/\/(execute|execution|native-pilot|source-smoke|protected-capture)(\/|$)/i.test(r.path)),false);
  assert.deepEqual(errors,[]);
  report.reopenedSource=true;report.credentialsNotPersisted=true;report.noExecutionRequests=true;
  report.passed=true;
  await writeFile(reportPath,JSON.stringify(report,null,2),{flag:'wx'});
  console.log('V9 real Host browser journey passed.');
}finally{
  await browser.close();
}
