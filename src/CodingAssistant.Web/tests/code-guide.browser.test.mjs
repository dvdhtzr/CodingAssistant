// The owner's path from a pasted GitHub address to a downloaded guide, on the built page with fixture data.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { chromium } from 'playwright';
import { A, install, serve } from '../scripts/ui-fixtures.mjs';

const sha = '3f9c1e7a5b2d4f6081a3c5e7f90b1d2c4e6a8f01';
const importId = '6'.repeat(32),
  guideId = '8'.repeat(32);
const time = '2026-12-23T00:00:00Z';
const saved = {
  id: importId,
  projectId: A,
  repositoryUrl: 'https://github.com/example/recipe-box',
  commitSha: sha,
  sourceRevision: 'd'.repeat(64),
  coverage: 'Full',
  indexedFiles: 4,
  excludedFiles: 3,
  createdUtc: time,
};
const at = (name, detail, path, line) => ({ name, detail, path, line });
const list = (...items) => ({ total: items.length, items });
const facts = {
  files: 4,
  lines: 412,
  languages: [
    { name: 'Python', files: 3, lines: 380 },
    { name: 'Markdown', files: 1, lines: 32 },
  ],
  projects: list(at('recipe-box', 'Python project', 'pyproject.toml', 1)),
  entryPoints: list(at('app.py', 'Python program start', 'app.py', 4)),
  dependencies: list(at('flask', 'Python package, >=3.0', 'pyproject.toml', 7)),
  tests: list(at('test_app.py', 'Test file', 'tests/test_app.py', 1)),
  automation: list(),
  documents: list(at('README.md', 'Document', 'README.md', 1)),
};
const runPlan = {
  outlook: 'Partly',
  totalParts: 2,
  parts: [
    {
      name: 'recipe-web',
      role: 'Web',
      tool: 'Node.js',
      packages: 3,
      build: 'npm run build',
      test: null,
      start: 'npm run dev',
      port: 5173,
      notes: [],
      path: 'web/package.json',
      line: 1,
    },
    {
      name: 'recipe-box',
      role: 'Program',
      tool: 'Python',
      packages: 0,
      build: null,
      test: null,
      start: null,
      port: null,
      notes: [
        {
          stops: true,
          text: "The app can't run Python projects yet.",
          path: 'pyproject.toml',
          line: 1,
        },
      ],
      path: 'pyproject.toml',
      line: 1,
    },
  ],
  notes: [
    {
      stops: false,
      text: 'It mentions Ollama, a separate program.',
      path: 'app.py',
      line: 2,
    },
  ],
};
const say = (text, path, startLine, endLine) => ({ text, path, startLine, endLine });
const parts = [
  [
    'Purpose',
    'What it does',
    [say('It keeps a list of recipes and shows them on a web page.', 'app.py', 2, 4)],
  ],
  [
    'Structure',
    'How it is built up',
    [say('The program starts in app.py, which answers web requests.', 'app.py', 4, 5)],
  ],
  [
    'Changes',
    'Where to change what',
    [say('To change what a recipe holds, look at the Recipe class.', 'app.py', 1, 3)],
  ],
  [
    'Questions',
    'Open questions',
    [say('Should a deleted recipe be kept somewhere?', 'app.py', 3, 3)],
  ],
].map(([kind, heading, statements]) => ({
  kind,
  heading,
  answered: true,
  leftOut: kind === 'Questions' ? 2 : 0,
  statements,
}));
const guide = (status, count) => ({
  id: guideId,
  status,
  errorCode: null,
  jobId: '9'.repeat(32),
  model: 'fixture:7b',
  createdUtc: time,
  updatedUtc: time,
  sections: parts.slice(0, count),
});
const started = {
  id: '7'.repeat(32),
  sourceSha256: 'c'.repeat(64),
  state: 'Running',
  step: 'Build',
  stepPart: 'recipe-web',
  outcome: null,
  reason: null,
  containersRemoved: false,
  startedUtc: time,
  finishedUtc: null,
  steps: [],
};
const ended = (state, outcome = null, reason = null, steps = []) => ({
  ...started,
  state,
  outcome,
  reason,
  steps,
  containersRemoved: true,
  finishedUtc: time,
});
const runStep = (kind, status, more = {}) => ({
  kind,
  part: kind === 'Safety' ? '' : 'recipe-web',
  status,
  seconds: 3,
  output: '',
  passed: null,
  failed: null,
  skipped: null,
  failedTests: [],
  ...more,
});
const change = (status, more = {}) => ({
  id: '5'.repeat(32),
  sourceRevision: saved.sourceRevision,
  request: 'Show how long each recipe takes.',
  status,
  errorCode: null,
  model: 'local:9b',
  summary: null,
  patch: null,
  patchSha256: null,
  createdUtc: time,
  ...more,
});
const shot = async (page, name) => {
  if (process.env.CA_SHOTS)
    await page.screenshot({ path: `${process.env.CA_SHOTS}/${name}.png`, fullPage: true });
};

async function withPage(run) {
  const { server, url } = await serve();
  const browser = await chromium.launch();
  try {
    const page = await browser.newPage({
      viewport: { width: 1280, height: 900 },
      deviceScaleFactor: process.env.CA_SHOTS ? 2 : 1,
    });
    page.setDefaultTimeout(8000);
    const state = {
      imported: false,
      guide: null,
      posts: [],
      runs: [],
      allowed: false,
      changes: [],
    };
    await install(page, () => ({ run: null }));
    const project = {
      id: A,
      title: 'example/recipe-box',
      objective: 'Understand the public GitHub project.',
      createdUtc: time,
      revision: 1,
    };
    await page.route(/\/api\/projects(\?.*)?$/, (route) => route.fulfill({ json: [project] }));
    await page.route('**/api/projects/' + A, (route) => route.fulfill({ json: project }));
    await page.route('**/api/projects/' + A + '/atlas-imports**', async (route) => {
      const request = route.request(),
        path = new URL(request.url()).pathname.split('/atlas-imports')[1];
      const view = () => ({
        import: saved,
        facts,
        run: runPlan,
        leftOut: ['EXCLUDED_UNSUPPORTED_FILE_TYPE:3'],
        sectionCount: 4,
        guide: state.guide,
      });
      if (path.includes('/changes')) {
        if (request.method() === 'POST') {
          state.posts.push({ path, body: request.postDataJSON() });
          state.changes = [change('Running')];
        }
        return route.fulfill({ json: { importId, changes: state.changes } });
      }
      if (path.includes('/runs')) {
        if (request.method() === 'POST') {
          state.posts.push({ path, body: request.postDataJSON() });
          state.runs = path.endsWith('/cancel') ? [ended('Interrupted')] : [started];
        }
        return route.fulfill({
          json: {
            importId,
            sourceRevision: saved.sourceRevision,
            sourceSha256: state.allowed ? 'c'.repeat(64) : null,
            dockerReady: true,
            parts: [{ name: 'recipe-web', build: true, test: true, start: true }],
            runs: state.runs,
          },
        });
      }
      if (path === '') return route.fulfill({ json: state.imported ? [saved] : [] });
      if (path.endsWith('/file'))
        return route.fulfill({
          json: {
            path: new URL(request.url()).searchParams.get('path'),
            sha256: 'a'.repeat(64),
            content: 'class Recipe:\n    name = ""\n    steps = []\nprint("start")\nrun()\n',
          },
        });
      if (path.endsWith('/markdown'))
        return route.fulfill({
          contentType: 'text/markdown',
          body: '# Guide\n\nNot built or run.\n',
        });
      if (request.method() === 'POST') {
        state.posts.push({ path, body: request.postDataJSON() });
        state.guide = path.endsWith('/cancel') ? guide('Interrupted', 1) : guide('Running', 1);
      }
      return route.fulfill({ json: view() });
    });
    await page.route('**/api/projects/open-github', async (route) => {
      state.posts.push({ path: 'open', body: route.request().postDataJSON() });
      if (state.refuse) return route.fulfill({ status: 503, json: { error: state.refuse } });
      state.imported = true;
      return route.fulfill({ json: { projectId: A, import: saved } });
    });
    await run(page, url, state);
  } finally {
    await browser.close();
    await new Promise((resolve) => server.close(resolve));
  }
}

test('a pasted commit becomes a project, its facts, and a guide to download', async () => {
  await withPage(async (page, url, state) => {
    await page.goto(url);
    await page.getByRole('banner').getByRole('button', { name: 'Open a GitHub project' }).click();
    const open = page.getByRole('button', { name: 'Open project', exact: true });
    const address = page.getByLabel('Address on GitHub');
    await address.fill('https://github.com/example/recipe-box');
    await page.getByText('the newest version of').waitFor();
    await shot(page, '0-newest');
    await address.fill('https://github.com/example/recipe-box/tree/main');
    assert.equal(await open.isDisabled(), true); // A branch can change, so it does not name a version.
    await page.getByLabel('Commit', { exact: true }).waitFor();
    await address.fill('https://github.com/example/recipe-box/commit/' + sha);
    await page.getByText(sha).waitFor();
    await shot(page, '1-open');

    state.refuse = 'ATLAS_REPOSITORY_NOT_ACCESSIBLE';
    await open.click();
    await page.getByRole('alert').getByText('GitHub has no public project or commit').waitFor();
    state.refuse = null;
    await open.click();

    const next = page.getByRole('region', { name: 'Next step' });
    await next.getByRole('heading', { name: 'Get a guide to this code' }).waitFor();
    assert.equal(state.posts.length, 2); // Opening a project starts no model.
    assert.deepEqual(state.posts[0].body, state.posts[1].body); // Trying again repeats the same request.
    assert.equal(await next.locator('button.primary').count(), 1);
    await page.getByText(sha).waitFor();
    await page.getByText('Dependencies').click();
    await page.getByText('pyproject.toml, line 7').waitFor();
    const runs = page.getByRole('region', { name: 'How it would run' });
    await runs.getByText('3 packages to download').waitFor();
    await runs.getByText("The app can't run Python projects yet.").waitFor();
    assert.equal(await runs.getByRole('button').count(), 0); // It only describes; nothing starts here.
    await shot(page, '2-facts');

    await next.getByRole('button', { name: 'Write the guide' }).click();
    await next.getByText('Writing part 2 of 4: How it is built up').waitFor();
    assert.deepEqual(state.posts[2].body, { sourceRevision: saved.sourceRevision });
    state.guide = guide('Completed', 4);
    await next.getByRole('heading', { name: 'Your guide is ready' }).waitFor();
    const text = page.getByRole('region', { name: 'Guide', exact: true });
    await text.getByText('2 sentences were left out').waitFor();
    assert.equal(await text.getByText('Risks').count(), 0);
    await text.getByText('app.py, lines 2 to 4').click();
    await text.getByText('steps = []').waitFor();
    await shot(page, '3-guide');

    const waiting = page.waitForEvent('download');
    await next.getByRole('button', { name: 'Download as Markdown' }).click();
    const file = await waiting;
    assert.equal(file.suggestedFilename(), 'recipe-box-3f9c1e7a5b2d-guide.md');
    assert.match(await readFile(await file.path(), 'utf8'), /Not built or run/);
  });
});

test('a project address alone opens its newest commit, looked up once', async () => {
  await withPage(async (page, url, state) => {
    let lookups = 0;
    await page.route('**/api/github/newest-commit**', async (route) => {
      lookups++;
      assert.equal(
        new URL(route.request().url()).searchParams.get('repositoryUrl'),
        saved.repositoryUrl,
      );
      if (lookups === 1)
        return route.fulfill({ status: 503, json: { error: 'ATLAS_NEWEST_COMMIT_UNKNOWN' } });
      return route.fulfill({
        json: { repositoryUrl: saved.repositoryUrl, commitSha: saved.commitSha },
      });
    });
    await page.goto(url);
    await page.getByRole('banner').getByRole('button', { name: 'Open a GitHub project' }).click();
    await page.getByLabel('Address on GitHub').fill(saved.repositoryUrl);
    const open = page.getByRole('button', { name: 'Open project', exact: true });
    await open.click();
    await page.getByRole('alert').getByText('did not say which version is the newest').waitFor();
    assert.equal(state.posts.length, 0);
    state.refuse = 'ATLAS_REPOSITORY_DOWNLOAD_FAILED';
    await open.click();
    await page.getByRole('alert').getByText('did not finish').waitFor();
    state.refuse = null;
    await open.click();
    await page.getByRole('heading', { name: 'Get a guide to this code' }).waitFor();
    await page.getByText(sha).waitFor();
    assert.equal(lookups, 2); // Trying the download again keeps the commit that was found.
    assert.deepEqual(state.posts[0].body, state.posts[1].body);
    assert.equal(state.posts[0].body.commitSha, sha);
  });
});

test('the owner can stop a guide and start it again, and it fits a narrow window', async () => {
  await withPage(async (page, url, state) => {
    state.imported = true;
    state.guide = guide('Running', 1);
    await page.setViewportSize({ width: 390, height: 800 });
    await page.goto(url + '#project=' + A + '&view=guide');
    const next = page.getByRole('region', { name: 'Next step' });
    await next.getByRole('button', { name: 'Stop' }).click();
    await next.getByRole('heading', { name: 'The guide was not finished' }).waitFor();
    assert.match(state.posts[0].path, /\/cancel$/);
    assert.equal(
      await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth),
      true,
    );
    await shot(page, '4-narrow');
    await next.getByRole('button', { name: 'Write the guide again' }).click();
    await next.getByRole('heading', { name: 'The guide is being written' }).waitFor();
  });
});

test('a project without imported code has no code guide in its menu', async () => {
  await withPage(async (page, url) => {
    await page.goto(url + '#project=' + A + '&view=home');
    await page.getByRole('button', { name: 'Overview', exact: true }).waitFor();
    await page.getByRole('region', { name: 'Next step' }).waitFor();
    assert.equal(await page.getByRole('button', { name: 'Code guide' }).count(), 0);
  });
});

test('one approval builds and tests an allowed version, and the result says what failed', async () => {
  await withPage(async (page, url, state) => {
    state.imported = true;
    state.allowed = true;
    await page.goto(url + '#project=' + A + '&view=guide');
    const runs = page.getByRole('region', { name: 'Build and test' });
    await runs.getByRole('heading', { name: 'Build and test this version?' }).waitFor();
    await runs.getByText('recipe-web: build, test and start').waitFor();
    assert.equal(await runs.getByRole('button').count(), 1); // One clear click per approval.
    await shot(page, '5-build-ask');

    await runs.getByRole('button', { name: 'Build and test once in Docker' }).click();
    await runs.getByText('Building recipe-web.').waitFor();
    assert.deepEqual(state.posts, [
      {
        path: '/' + importId + '/runs',
        body: {
          sourceRevision: saved.sourceRevision,
          sourceSha256: 'c'.repeat(64),
          acceptContainerRun: true,
        },
      },
    ]);
    await shot(page, '6-build-running');

    const picture = (await page.screenshot({ type: 'jpeg', quality: 20 })).toString('base64');
    state.runs = [
      ended('Recorded', 'Failed', null, [
        runStep('Safety', 'Passed', { output: '62 attempts to get out were blocked.' }),
        runStep('Download', 'Passed'),
        runStep('Build', 'Passed'),
        runStep('Test', 'Failed', {
          passed: 9,
          failed: 1,
          skipped: 0,
          output: 'Expected: 4 <img src=x onerror=alert(1)>',
          failedTests: ['RecipeTests.Adds'],
        }),
        runStep('Start', 'Passed', {
          page: { status: 200, title: 'Recipes <img src=x>', jpeg: picture },
        }),
      ]),
    ];
    await runs.getByRole('heading', { name: 'Some tests fail' }).waitFor();
    await runs.getByText('1 of 10 tests failed.').waitFor();
    await runs.getByText('RecipeTests.Adds').waitFor(); // The failed step is open already.
    await runs.getByText('Expected: 4 <img').waitFor();
    // Only the picture itself; what the project wrote stays text.
    assert.equal(await runs.locator('img').count(), 1);
    await runs.getByRole('img', { name: 'First page of recipe-web' }).waitFor();
    await runs.getByText('recipe-web answered with 200: “Recipes <img src=x>”').waitFor();
    await runs.getByRole('button', { name: 'Build and test again' }).waitFor();
    await shot(page, '7-build-result');

    await page.setViewportSize({ width: 390, height: 800 });
    assert.equal(
      await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth),
      true,
    );
    await runs.getByRole('button', { name: 'Build and test again' }).click();
    await runs.getByRole('button', { name: 'Stop' }).click();
    await runs.getByRole('heading', { name: 'The run was stopped' }).waitFor();
    assert.match(state.posts.at(-1).path, /\/cancel$/);
  });
});

test('the owner describes a change, reads the edits and downloads the patch', async () => {
  await withPage(async (page, url, state) => {
    state.imported = true;
    await page.goto(url + '#project=' + A + '&view=guide');
    const changes = page.getByRole('region', { name: 'Change the code' });
    const propose = changes.getByRole('button', { name: 'Propose the change' });
    await propose.waitFor();
    assert.equal(await propose.isDisabled(), true);
    await changes.getByLabel('What should be different?').fill('Show how long each recipe takes.');
    await propose.click();
    await changes.getByRole('heading', { name: 'The change is being prepared' }).waitFor();
    assert.deepEqual(state.posts.at(-1), {
      path: '/' + importId + '/changes',
      body: {
        sourceRevision: saved.sourceRevision,
        request: 'Show how long each recipe takes.',
      },
    });

    const patch = [
      'diff --git a/app.py b/app.py',
      '--- a/app.py',
      '+++ b/app.py',
      '@@ -1,2 +1,3 @@',
      ' steps = []',
      '-minutes = 0',
      '+minutes = 5',
      '+note = "<img src=x onerror=alert(1)>"',
      '',
    ].join('\n');
    state.changes = [change('Proposed', { summary: 'Each recipe shows its minutes.', patch })];
    await changes.getByRole('heading', { name: 'Proposed change' }).waitFor();
    await changes.getByText('Not built or tested yet.').waitFor();
    await changes.getByText('− minutes = 0').waitFor();
    await changes.getByText('+ minutes = 5').waitFor();
    assert.equal(await changes.locator('img').count(), 0);
    assert.equal(await changes.locator('button.primary').count(), 1);
    await shot(page, '8-change');

    const waiting = page.waitForEvent('download');
    await changes.getByRole('button', { name: 'Download the patch' }).click();
    const file = await waiting;
    assert.equal(file.suggestedFilename(), 'recipe-box-3f9c1e7a5b2d-555555.patch');
    assert.equal(await readFile(await file.path(), 'utf8'), patch);
  });
});

test('a version that is not allowed has no button that starts it', async () => {
  await withPage(async (page, url, state) => {
    state.imported = true;
    await page.goto(url + '#project=' + A + '&view=guide');
    const runs = page.getByRole('region', { name: 'Build and test' });
    await runs.getByText('This version is not allowed').waitFor();
    assert.equal(await runs.getByRole('button').count(), 0);
  });
});
