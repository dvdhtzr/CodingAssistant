import { test } from 'node:test';
import assert from 'node:assert/strict';
import {
  githubAddress,
  guidePage,
  guideSteps,
  openedProject,
  placeWords,
  reasonWords,
  writing,
} from '../src/product/guideModel.ts';

const sha = 'a'.repeat(40),
  project = 'b'.repeat(32),
  importId = 'c'.repeat(32),
  none = { total: 0, items: [] };
const saved = {
  id: importId,
  projectId: project,
  repositoryUrl: 'https://github.com/example/shop',
  commitSha: sha,
  sourceRevision: 'd'.repeat(64),
  coverage: 'Full',
  indexedFiles: 1,
  excludedFiles: 0,
  createdUtc: '2026-12-23T00:00:00Z',
};
const statement = { text: 'Orders are kept here.', path: 'src/Order.cs', startLine: 2, endLine: 4 };
const run = {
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
const page = (guide: unknown) => ({
  import: saved,
  facts: {
    files: 1,
    lines: 5,
    languages: [{ name: 'C#', files: 1, lines: 5 }],
    projects: none,
    entryPoints: none,
    dependencies: none,
    tests: none,
    automation: none,
    documents: none,
  },
  run,
  leftOut: [],
  sectionCount: 4,
  guide,
});
const guide = (over = {}) => ({
  id: 'e'.repeat(32),
  status: 'Running',
  errorCode: null,
  jobId: null,
  model: 'fixture:7b',
  createdUtc: '2026-12-23T00:00:00Z',
  updatedUtc: '2026-12-23T00:00:00Z',
  sections: [
    {
      kind: 'Purpose',
      heading: 'What it does',
      answered: true,
      leftOut: 0,
      statements: [statement],
    },
  ],
  ...over,
});

test('a pasted address gives the exact commit, or says that one is missing', () => {
  const url = 'https://github.com/example/shop';
  assert.equal(githubAddress(` ${url}/commit/${sha} `)?.commitSha, sha);
  assert.equal(githubAddress(`${url}/tree/${sha}/`)?.commitSha, sha);
  assert.deepEqual(githubAddress(url + '.git'), {
    repositoryUrl: url,
    name: 'example/shop',
    commitSha: null,
    branch: null,
  });
  assert.equal(githubAddress(url + '/tree/main')?.branch, 'main');
  assert.equal(githubAddress(url + '/commit/abc1234')?.commitSha, null);
});

test('any other address is refused', () => {
  for (const bad of [
    '',
    'example/shop',
    'http://github.com/example/shop',
    'https://github.com.evil.example/a/b',
    'https://github.com@evil.example/a/b',
    'https://github.com/example',
    'https://github.com/example/shop?x=1',
    'https://github.com/example/shop/blob/main/a.cs',
    'https://gitlab.com/example/shop',
  ])
    assert.equal(githubAddress(bad), null, bad);
});

test('an opened project must be the commit that was asked for', () => {
  const asked = { repositoryUrl: saved.repositoryUrl, commitSha: sha };
  assert.equal(openedProject({ projectId: project, import: saved }, asked).projectId, project);
  assert.throws(() =>
    openedProject({ projectId: project, import: saved }, { ...asked, commitSha: 'f'.repeat(40) }),
  );
});

test('a guide page is read only for its own import, with its parts in order', () => {
  assert.equal(guidePage(page(null), project, importId).guide, null);
  assert.equal(guidePage(page(guide()), project, importId).guide?.sections.length, 1);
  assert.throws(() => guidePage(page(guide()), project, 'f'.repeat(32)));
  assert.throws(() => guidePage(page(guide({ status: 'Approved' })), project, importId));
  const part = guide().sections[0];
  assert.throws(() =>
    guidePage(page(guide({ sections: [{ ...part, kind: 'Questions' }] })), project, importId),
  );
  for (const wrong of [{ path: '../secret' }, { startLine: 0 }, { endLine: 1 }])
    assert.throws(() =>
      guidePage(
        page(guide({ sections: [{ ...part, statements: [{ ...statement, ...wrong }] }] })),
        project,
        importId,
      ),
    );
});

test('a run plan with an unknown word or a wrong count is refused', () => {
  const read = (over: object) =>
    guidePage({ ...page(null), run: { ...run, ...over } }, project, importId).run;
  assert.equal(read({}).parts[0].port, 5173);
  assert.throws(() => read({ outlook: 'Certain' }));
  assert.throws(() => read({ totalParts: 1 }));
  assert.throws(() => read({ parts: [{ ...run.parts[0], role: 'Admin' }] }));
  assert.throws(() => read({ notes: [{ ...run.notes[0], path: '../secret' }] }));
});

test('progress and reasons are in plain words', () => {
  assert.equal(writing(1), 'Writing part 2 of 4: How it is built up');
  assert.equal(writing(4), 'Writing part 4 of 4: Open questions');
  assert.equal(placeWords('a.cs', 3, 3), 'a.cs, line 3');
  assert.equal(guideSteps(null)[2].state, 'Now');
  assert.equal(reasonWords(null), 'It was stopped.');
  assert.match(reasonWords('SOMETHING_NEW'), /SOMETHING_NEW/);
  assert.doesNotMatch(reasonWords('MODEL_OUTPUT_REJECTED'), /[A-Z]_[A-Z]/);
});
