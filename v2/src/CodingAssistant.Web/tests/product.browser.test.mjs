// Test-only built-product fixture. Real Host contracts and auth are tested separately.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { readFile } from 'node:fs/promises';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { chromium } from 'playwright';

const root = fileURLToPath(new URL('../../CodingAssistant.Host/wwwroot/product/', import.meta.url));
const A = 'a'.repeat(32), B = 'b'.repeat(32), C = 'c'.repeat(32);
const time = '2026-12-12T00:00:00Z';
const project = (id, title, objective) => ({ id, title, objective, createdUtc: time, revision: 1 });
const featureFlags = { knowledgeEnabled: false, mcpFixtureEnabled: false, observatoryEnabled: false,
  observatoryRoleCoverageEnabled: false, observatoryProtectedCaptureEnabled: false };

const roleKeys = ['ProductOwner','SolutionArchitect','TechnicalLead','SoftwareEngineer','LeadSoftwareEngineer','QaEngineer'];
const roleTitles = ['Product Owner','Solution Architect','Technical Lead','Software Engineer','Lead Software Engineer','QA Engineer'];
const fixtureRoster = { engine: 'Microsoft Agent Framework', agents: roleKeys.map((role,i)=>({role,title:roleTitles[i],goal:'Fixture goal',backstory:'Fixture identity',workingStyle:'Fixture',allowedSkillScopes:[],canExecuteCode:false})) };
const fixtureModels = { agents: roleKeys.map(role=>({role,model:'fixture:7b',overridden:false,source:'HostConfiguration'})) };

async function withBrowser(run) {
  const server = createServer(async (req, res) => {
    const path = new URL(req.url, 'http://127.0.0.1').pathname;
    const asset = /^\/product\/assets\/([A-Za-z0-9_-]+\.(?:js|css))$/.exec(path);
    const file = path === '/' ? 'product.html' : asset ? join('assets', asset[1]) : null;
    if (!file) { res.writeHead(404).end(); return; }
    try {
      const body = await readFile(join(root, file));
      res.writeHead(200, {
        'Content-Type': file.endsWith('.js') ? 'text/javascript' : file.endsWith('.css') ? 'text/css' : 'text/html',
        'Content-Security-Policy': "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; img-src 'self' data:; base-uri 'none'; frame-ancestors 'none'; form-action 'none'",
        'Cache-Control': 'no-store',
      }).end(body);
    } catch { res.writeHead(404).end(); }
  });
  await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
  let browser;
  try {
    browser = await chromium.launch();
    const page = await browser.newPage({ viewport: { width: 1440, height: 900 } });
    await run(page, 'http://127.0.0.1:' + server.address().port + '/');
  } finally {
    await browser?.close();
    await new Promise(resolve => server.close(resolve));
  }
}

test('built studio creates, switches, reloads and deletes exact projects without cross-project or payload leakage', { timeout: 60_000 }, async () => {
  await withBrowser(async (page, url) => {
    const records = new Map([[A, project(A, 'Fixture A', 'Objective A')], [B, project(B, 'Fixture B', 'Objective B')]]);
    const writes = [], unexpected = [];
    let busyDelete = true, loseCreateResponse = true, slowA = false;
    let pendingA;
    const aStarted = new Promise(resolve => { pendingA = resolve; });
    await page.route('**/api/**', async route => {
      const request = route.request(), u = new URL(request.url()), path = u.pathname, method = request.method();
      const json = (value, status = 200) => route.fulfill({ json: value, status });
      if (path === '/api/local-session') return json({ sessionToken: 'd'.repeat(64), lifetimeSeconds: 3600 });
      assert.equal(request.headers().authorization, 'Bearer ' + 'd'.repeat(64));
      assert.equal(u.searchParams.has('access_token'), false);
      if (path.startsWith('/api/activity-hub')) return route.fulfill({ status: 503 });
      if (path === '/api/status') return json({ product: 'CodingAssistant', generation: 'v2', localOnly: true, executionEnabled: false });
      if (path === '/api/features') return json(featureFlags);
      if (path === '/api/agents/roster') return json(fixtureRoster);
      if (/^\/api\/projects\/[a-f0-9]{32}\/agent-models$/.test(path)) return json(fixtureModels);
      if (/^\/api\/projects\/[a-f0-9]{32}\/inference-leases$/.test(path)) return json({leases:[]});
      if (path === '/api/projects' && method === 'GET') return json([...records.values()]);
      if (path === '/api/projects' && method === 'POST') {
        const body = request.postDataJSON();
        writes.push(body);
        assert.match(body.requestId, /^[a-f0-9]{32}$/);
        const saved = project(C, body.title, body.objective);
        records.set(C, saved);
        if (loseCreateResponse) { loseCreateResponse = false; return route.abort('failed'); }
        return json(saved, 201);
      }
      const match = /^\/api\/projects\/([a-f0-9]{32})(\/activity)?$/.exec(path);
      if (match) {
        const [, id, activity] = match;
        const saved = records.get(id);
        if (!saved) return json({ error: 'NOT_FOUND' }, 404);
        if (activity) {
          const after = Number(u.searchParams.get('after'));
          const events = after < 2 ? [{ sequence: 2, label: 'Saved activity ' + saved.title, kind: 'JobSucceeded', actor: 'Host',
            category: 'Engineering', origin: 'HostObservation', createdUtc: time, payload: { private: 'secret-canary' } }] : [];
          return json({ events, nextAfter: events.length ? 2 : after });
        }
        if (method === 'DELETE') {
          if (busyDelete) return json({ error: 'PROJECT_BUSY' }, 409);
          records.delete(id); return route.fulfill({ status: 204 });
        }
        if (method === 'GET') {
          if (id === A && slowA) {
            pendingA();
            await new Promise(resolve => setTimeout(resolve, 1000));
            try { return await json(saved); } catch { return; }
          }
          return json(saved);
        }
      }
      unexpected.push(method + ' ' + path);
      return route.fulfill({ status: 404 });
    });
    await page.goto(url);
    await page.getByRole('heading', { name: 'Build software with your team.' }).waitFor();
    assert.equal(await page.getByText('Observatory not enabled').count(), 1);
    await page.getByRole('button', { name: 'Fixture A', exact: true }).click();
    await page.getByText('Objective A', { exact: true }).waitFor();
    await page.getByRole('button', { name: 'Fixture B', exact: true }).click();
    await page.getByText('Objective B', { exact: true }).waitFor();
    slowA = true;
    await page.getByRole('button', { name: 'Fixture A', exact: true }).click();
    await aStarted;
    await page.getByRole('button', { name: 'Fixture B', exact: true }).click();
    await page.getByText('Objective B', { exact: true }).waitFor();
    await page.waitForTimeout(1200);
    assert.equal(await page.getByText('Objective A', { exact: true }).count(), 0);
    await page.getByText('Saved activity Fixture B', { exact: true }).waitFor();
    assert.equal(await page.getByText('secret-canary').count(), 0);
    await page.reload();
    await page.getByText('Objective B', { exact: true }).waitFor();
    if (await page.getByRole('button', { name: 'Switch to light theme' }).count())
      await page.getByRole('button', { name: 'Switch to light theme' }).click();
    else await page.getByRole('button', { name: 'Switch to dark theme' }).click();
    const theme = await page.locator('html').getAttribute('data-theme');
    await page.reload();
    await page.getByText('Objective B', { exact: true }).waitFor();
    assert.equal(await page.locator('html').getAttribute('data-theme'), theme);
    assert.deepEqual(await page.evaluate(() => Object.keys(localStorage)), ['ca-v9-theme']);

    await page.getByRole('button', { name: /New project/ }).click();
    await page.getByLabel('Project objective').fill('Build a fixture tool');
    await page.getByRole('button', { name: 'Create project', exact: true }).click();
    await page.getByRole('button', { name: 'Retry same request' }).waitFor();
    assert.equal(writes.length, 1);
    await page.getByRole('button', { name: 'Retry same request' }).click();
    await page.getByRole('heading', { name: 'Build a fixture tool', exact: true }).waitFor();
    assert.deepEqual(writes[0], writes[1]);
    await page.getByRole('button', { name: 'Delete project', exact: true }).click();
    await page.getByRole('button', { name: 'Cancel', exact: true }).click();
    assert.equal(records.has(C), true);
    await page.getByRole('button', { name: 'Delete project', exact: true }).click();
    await page.getByRole('button', { name: 'Confirm deletion' }).click();
    await page.getByText(/PROJECT_BUSY/).waitFor();
    assert.equal(records.has(C), true);
    busyDelete = false;
    await page.getByRole('button', { name: 'Delete project', exact: true }).click();
    await page.getByRole('button', { name: 'Confirm deletion' }).click();
    await page.getByRole('heading', { name: 'Build software with your team.' }).waitFor();
    assert.equal(records.has(C), false);
    await page.setViewportSize({ width: 390, height: 844 });
    assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true);
    assert.deepEqual(unexpected, []);
  });
});

test('manual owner token uses only Authorization and is not persisted', { timeout: 45_000 }, async () => {
  await withBrowser(async (page, url) => {
    const token = 'e'.repeat(64);
    let authenticated = 0;
    await page.route('**/api/**', async route => {
      const req = route.request(), u = new URL(req.url());
      if (u.pathname === '/api/local-session') return route.fulfill({ status: 404 });
      assert.equal(req.headers().authorization, 'Bearer ' + token);
      assert.equal(req.url().includes(token), false);
      authenticated++;
      if (u.pathname === '/api/status') return route.fulfill({ json: { product: 'CodingAssistant', generation: 'v2', localOnly: true, executionEnabled: false } });
      if (u.pathname === '/api/features') return route.fulfill({ json: featureFlags });
      if (u.pathname === '/api/projects') return route.fulfill({ json: [] });
      return route.fulfill({ status: 503 });
    });
    await page.goto(url);
    await page.getByLabel('Configured owner token').fill(token);
    await page.getByRole('button', { name: 'Connect', exact: true }).click();
    await page.getByRole('heading', { name: 'Build software with your team.' }).waitFor();
    assert.equal(authenticated, 3);
    assert.equal(await page.evaluate(t => JSON.stringify(localStorage).includes(t) || JSON.stringify(sessionStorage).includes(t), token), false);
    await page.reload();
    await page.getByLabel('Configured owner token').waitFor();
  });
});

test('saved discovery, exact owner review, architecture decisions and plan approval are connected', {timeout:60_000},async()=>{
  await withBrowser(async(page,url)=>{
    const h='f'.repeat(64), stackHash='1'.repeat(64), styleHash='2'.repeat(64), archHash='3'.repeat(64), planHash='4'.repeat(64);
    const saved=project(A,'Planning fixture','Build an offline calculator');
    let interview={projectId:A,model:null,lastSequence:0,readyForSpecification:false,nextTurnIsFinalAnswer:false,messages:[],specification:null};
    const decisions=new Map();let plan=null;
    const writes=[];const unexpected=[];let staleOnce=true;
    const readiness=()=>({status:decisions.size===2&&[...decisions.values()].every(d=>d.status==='Approved')?'Ready':'Incomplete',
      readyForSourceGeneration:decisions.size===2&&[...decisions.values()].every(d=>d.status==='Approved'),
      architectureSha256:decisions.size===2&&[...decisions.values()].every(d=>d.status==='Approved')?archHash:null,
      blockingTopics:['technology-stack','architecture-style'].filter(t=>decisions.get(t)?.status!=='Approved'),
      approvedChoices:[...decisions.values()].filter(d=>d.status==='Approved').map(d=>({topic:d.topic,revision:d.revision,proposalSha256:d.proposalSha256,
        selectedOptionId:d.selectedOptionId,label:d.options[0].label,benefit:d.options[0].benefit,tradeoff:d.options[0].tradeoff,runtimeProfileId:null}))});
    const message=(sequence,role,content,choice=null)=>({sequence,role,content,createdUtc:time,choice});
    await page.route('**/api/**',async route=>{
      const req=route.request(),u=new URL(req.url()),path=u.pathname,method=req.method();
      const json=(value,status=200)=>route.fulfill({json:value,status});
      if(path==='/api/local-session')return json({sessionToken:'d'.repeat(64),lifetimeSeconds:3600});
      assert.equal(req.headers().authorization,'Bearer '+'d'.repeat(64));
      if(path.startsWith('/api/activity-hub'))return route.fulfill({status:503});
      if(path==='/api/status')return json({product:'CodingAssistant',generation:'v2',localOnly:true,executionEnabled:false});
      if(path==='/api/features')return json(featureFlags);
      if(path==='/api/projects')return json([saved]);
      if(path==='/api/agents/roster')return json(fixtureRoster);
      if(!path.startsWith('/api/projects/'+A)){unexpected.push(path);return route.fulfill({status:404});}
      const suffix=path.slice(14+A.length);
      if(suffix==='')return json(saved);
      if(suffix==='/activity')return json({events:[],nextAfter:Number(u.searchParams.get('after'))});
      if(suffix==='/agent-models')return json(fixtureModels);
      if(suffix==='/inference-leases')return json({leases:[]});
      if(method==='GET'){
        if(suffix==='/interview')return json(interview);
        if(suffix==='/architecture-decisions')return json({schemaVersion:1,decisions:[...decisions.values()]});
        if(suffix==='/implementation-plan')return json({schemaVersion:1,plan,history:plan?[plan]:[],architecture:readiness()});
        if(suffix.endsWith('/history'))return json({schemaVersion:1,decisions:[decisions.get(suffix.split('/')[2])].filter(Boolean)});
      }
      if(method==='POST'){
        const body=req.postDataJSON();writes.push({suffix,body});
        if(suffix==='/interview/turns'){
          assert.equal(body.expectedSequence,interview.lastSequence);
          if(interview.lastSequence===0){
            assert.equal(body.message,null);assert.equal(body.model,null);
            interview={...interview,model:'fixture:7b',lastSequence:1,messages:[message(1,'assistant','Which operations do you need?',{kind:'multiple',options:['Add','Subtract','Multiply']})]};
          }else{
            assert.equal(body.model,'fixture:7b');assert.equal(body.message,'Add; Multiply\nKeep history');
            interview={...interview,lastSequence:3,readyForSpecification:true,messages:[...interview.messages,message(2,'owner',body.message),message(3,'assistant','Requirements are ready for review.')]};
          }
          return json(interview);
        }
        if(suffix==='/interview/specifications'){
          assert.equal(body.expectedSequence,3);
          interview={...interview,specification:{version:1,model:'fixture:7b',content:'Saved requirements: offline calculator with history. <img src=x onerror=alert(1)>',sha256:h,status:'Draft',createdUtc:time,approvedUtc:null}};
          return json(interview);
        }
        if(suffix==='/interview/approval'){
          assert.deepEqual(body,{version:1,sha256:h});
          if(staleOnce){staleOnce=false;return json({error:'SPECIFICATION_CONFLICT'},409);}
          interview={...interview,specification:{...interview.specification,status:'Approved',approvedUtc:time}};return json(interview);
        }
        if(suffix==='/architecture-decisions/recommend'){
          assert.equal(body.specificationVersion,1);assert.equal(body.specificationSha256,h);assert.equal(body.expectedRevision,0);
          const topic=body.topic, digest=topic==='technology-stack'?stackHash:styleHash;
          const d={schemaVersion:1,projectId:A,topic,revision:1,specificationVersion:1,specificationSha256:h,recommendedOptionId:'first',
            rationale:'Fixture recommendation',options:[{id:'first',label:'First option',benefit:'Simple',tradeoff:'Limited',runtimeProfileId:null},
              {id:'second',label:'Second option',benefit:'Flexible',tradeoff:'Complex',runtimeProfileId:null}],
            proposalSha256:digest,status:'Proposed',selectedOptionId:null,proposedUtc:time,reviewedUtc:null,specificationCurrent:true,effectiveStatus:'Proposed'};
          decisions.set(topic,d);return json(d,201);
        }
        if(suffix.endsWith('/review')){
          const topic=suffix.split('/')[2],d=decisions.get(topic);
          assert.deepEqual(body,{schemaVersion:1,expectedRevision:1,proposalSha256:d.proposalSha256,action:'Approve',selectedOptionId:'first',confirmation:'APPROVE '+d.proposalSha256});
          const approved={...d,status:'Approved',effectiveStatus:'Approved',selectedOptionId:'first',reviewedUtc:time};decisions.set(topic,approved);return json(approved);
        }
        if(suffix==='/implementation-plan/generate'){
          assert.equal(body.architectureSha256,archHash);assert.equal(body.specificationSha256,h);assert.equal(body.expectedRevision,0);
          plan={projectId:A,revision:1,specificationVersion:1,specificationSha256:h,architectureSha256:archHash,model:'fixture:7b',
            outline:{summary:'Fixture implementation outline',tasks:[{id:'calculator',title:'Calculator',description:'Implement the calculator',dependsOn:[],acceptanceCriteria:['Adds two numbers']}],testStrategy:['Check arithmetic'],risks:[]},
            planSha256:planHash,status:'Proposed',effectiveStatus:'Proposed',createdUtc:time,approvedUtc:null,current:true};return json(plan,201);
        }
        if(suffix==='/implementation-plan/approve'){
          assert.deepEqual(body,{schemaVersion:1,expectedRevision:1,planSha256:planHash,confirmation:'APPROVE '+planHash});
          plan={...plan,status:'Approved',effectiveStatus:'Approved',approvedUtc:time};return json(plan);
        }
      }
      unexpected.push(method+' '+path);return route.fulfill({status:404});
    });
    await page.goto(url+'#project='+A+'&view=conversation');
    await page.getByRole('button',{name:'Begin discovery'}).click();
    await page.getByLabel('Add',{exact:true}).check();
    await page.getByLabel('Multiply',{exact:true}).check();
    await page.getByLabel('Custom answer or additional details').fill('Keep history');
    await page.getByRole('button',{name:'Activity',exact:true}).click();
    await page.getByRole('button',{name:'Conversation',exact:true}).click();
    assert.equal(await page.getByLabel('Custom answer or additional details').inputValue(),'Keep history');
    await page.getByRole('button',{name:'Send answer'}).click();
    await page.getByRole('button',{name:'Draft specification',exact:true}).click();
    await page.getByRole('button',{name:'Review approval'}).click();
    await page.getByRole('button',{name:'Approve specification',exact:true}).click();
    await page.getByText('SPECIFICATION_CONFLICT',{exact:true}).waitFor();
    assert.equal(writes.filter(x=>x.suffix==='/interview/approval').length,1);
    await page.getByRole('button',{name:'Review approval'}).click();
    await page.getByRole('button',{name:'Approve specification',exact:true}).click();
    await page.getByRole('button',{name:'Continue to architecture'}).click();
    assert.equal(await page.getByRole('button',{name:'Generate implementation plan'}).isDisabled(),true);
    for(const topic of ['technology-stack','architecture-style']){
      const section=page.locator('#review-'+topic);
      await section.getByRole('button',{name:'Request recommendation',exact:true}).click();
      await section.getByRole('button',{name:'Review selected choice'}).click();
      await section.getByRole('button',{name:'Approve architecture choice'}).click();
      await section.getByText('Approved',{exact:true}).waitFor();
    }
    await page.getByRole('button',{name:'Generate implementation plan'}).click();
    await page.getByRole('button',{name:'Review plan approval'}).click();
    await page.getByRole('button',{name:'Approve implementation plan'}).click();
    await page.getByText('Plan approved. Engineering admission is separate and is not yet integrated in this workspace.').waitFor();
    assert.equal(plan.status,'Approved');
    assert.deepEqual(unexpected,[]);
    assert.equal(await page.locator('.saved-text img').count(),0);
  });
});
