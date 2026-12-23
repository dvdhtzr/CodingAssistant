import { record, text } from './planningModel.ts';
import { date, digest, flag, id, nullable, rows } from './engineeringModel.ts';
import { safeInteger } from './model.ts';

const oneOf = <T extends string>(values: readonly T[], raw: unknown): T => {
  const found = values.find((v) => v === raw);
  if (!found) throw Error('Unknown saved value');
  return found;
};
const actions = [
  'open',
  'type',
  'choose',
  'tick',
  'untick',
  'click',
  'press',
  'reload',
  'restart',
  'expect',
  'expect-near',
  'expect-missing',
  'expect-field',
] as const;
const step = (raw: unknown) => {
  const s = record(raw);
  return {
    action: oneOf(actions, s.action),
    target: nullable(s.target ?? null, (v) => text(v, 140)),
    value: nullable(s.value ?? null, (v) => (v === '' ? '' : text(v, 200))),
  };
};
export type TestStep = ReturnType<typeof step>;
const testCase = (raw: unknown) => {
  const t = record(raw);
  return {
    id: text(t.id, 40),
    title: text(t.title, 200),
    sourceKind: text(t.sourceKind, 40),
    requirement: text(t.requirement, 200),
    steps: rows(t.steps, 30, step),
  };
};
export type TestCase = ReturnType<typeof testCase>;
const result = (raw: unknown) => {
  const r = record(raw);
  return {
    id: text(r.id, 40),
    title: text(r.title, 200),
    passed: flag(r.passed),
    step: nullable(r.step ?? null, (n) => safeInteger(n, 1)),
    failedStep: nullable(r.failedStep ?? null, step),
    reason: nullable(r.reason ?? null, (v) => text(v, 80)),
    seen: r.seen === '' ? '' : text(r.seen, 240),
  };
};
const statuses = [
  'CHECKS_PASSED_NOT_VERIFIED',
  'TESTS_FAILED',
  'BUILD_FAILED',
  'VERIFICATION_BLOCKED',
] as const;
const run = (raw: unknown) => {
  const r = record(raw);
  return {
    id: id(r.id),
    listId: id(r.listId),
    sourceSha256: digest(r.sourceSha256),
    state: oneOf(['Running', 'Recorded', 'Interrupted'] as const, r.state),
    stage: nullable(r.stage ?? null, (v) => text(v, 20)),
    status: nullable(r.status ?? null, (v) => oneOf(statuses, v)),
    reason: nullable(r.reason ?? null, (v) => text(v, 90)),
    containerId: nullable(r.containerId ?? null, digest),
    containerRemoved: flag(r.containerRemoved),
    startedUtc: date(r.startedUtc),
    problems: rows(r.problems, 20, (value) => {
      const p = record(value);
      return {
        code: text(p.code, 60),
        file: text(p.file, 140),
        reference: p.reference === '' ? '' : text(p.reference, 140),
      };
    }),
    results: rows(r.results, 20, result),
  };
};
export type TestRun = ReturnType<typeof run>;

export function webTestPage(raw: unknown) {
  const p = record(raw);
  return {
    version: nullable(p.version ?? null, (value) => {
      const v = record(value);
      return {
        runId: id(v.runId),
        sourceSha256: digest(v.sourceSha256),
        reviewBindingSha256: digest(v.reviewBindingSha256),
        files: safeInteger(v.files, 1),
        allowed: flag(v.allowed),
      };
    }),
    dockerReady: flag(p.dockerReady),
    dockerReason: nullable(p.dockerReason ?? null, (v) => text(v, 60)),
    list: nullable(p.list ?? null, (value) => {
      const l = record(value);
      return {
        id: id(l.id),
        status: oneOf(
          ['Writing', 'Proposed', 'Approved', 'Failed', 'Interrupted'] as const,
          l.status,
        ),
        errorCode: nullable(l.errorCode ?? null, (v) => text(v, 80)),
        testsSha256: nullable(l.testsSha256 ?? null, digest),
        changedByOwner: flag(l.changedByOwner),
        model: text(l.model, 160),
        tests: rows(l.tests, 20, testCase),
      };
    }),
    runs: rows(p.runs, 10, run),
  };
}
export type WebTestPage = ReturnType<typeof webTestPage>;

/** The list or run that is busy now. The page reads it again until it ends. */
export const busyWork = (page: WebTestPage | null) =>
  page?.runs.find((r) => r.state === 'Running')?.id ??
  (page?.list?.status === 'Writing' ? page.list.id : null);

export type Checked = { name: string; done: boolean; note: string };
/** What a run needs before the owner can start it. */
export const conditions = (page: WebTestPage): Checked[] => [
  {
    name: 'You approved the tests',
    done: page.list?.status === 'Approved',
    note: 'Approve the test list first.',
  },
  {
    name: 'Docker passed its safety check on this computer',
    done: page.dockerReady,
    note: dockerWords(page.dockerReason),
  },
  {
    name: 'This version of the code may run',
    done: page.version?.allowed === true,
    note: 'Running generated code is switched off. Only the hand-written samples can run now.',
  },
];
export const dockerWords = (reason: string | null) =>
  reason === 'NOT_SUPPORTED_HERE'
    ? 'This works only with Docker Desktop on Windows, in the app started from its own folder.'
    : (reason === 'NODE_CHANGED'
        ? 'Node.js was updated since the last check. '
        : reason === 'DOCKER_CHANGED'
          ? 'Docker was updated since the last check. '
          : reason === 'CHECKS_CHANGED'
            ? 'The checks themselves were changed since they last ran. '
            : 'It has not passed yet. ') + 'Run scripts\\windows\\Test-DockerSafety.ps1.';

/** The short name of an action, next to the name and the text that the owner can correct. */
export const actionWords: Readonly<Record<TestStep['action'], string>> = {
  open: 'Open the page',
  type: 'Type in a field',
  choose: 'Choose in a list',
  tick: 'Tick',
  untick: 'Untick',
  click: 'Click',
  press: 'Press a key',
  reload: 'Load the page again',
  restart: 'Open the project again',
  expect: 'See a text',
  'expect-near': 'See a text next to',
  'expect-missing': 'Not see a text',
  'expect-field': 'A field holds',
};
export function stepWords({ action, target, value }: TestStep): string {
  const quoted = '“' + value + '”';
  switch (action) {
    case 'open':
      return `Open the page ${target}`;
    case 'type':
      return value === '' ? `Empty the field “${target}”` : `Type ${quoted} in “${target}”`;
    case 'choose':
      return `Choose ${quoted} in “${target}”`;
    case 'tick':
      return `Tick “${target}”`;
    case 'untick':
      return `Untick “${target}”`;
    case 'click':
      return `Click “${target}”`;
    case 'press':
      return `Press ${target}`;
    case 'reload':
      return 'Load the page again';
    case 'restart':
      return 'Close the browser and open the project again';
    case 'expect':
      return `See ${quoted}`;
    case 'expect-near':
      return `See ${quoted} next to “${target}”`;
    case 'expect-missing':
      return `Not see ${quoted}`;
    case 'expect-field':
      return value === '' ? `“${target}” is empty` : `“${target}” holds ${quoted}`;
  }
}
const failures: Readonly<Record<string, string>> = {
  TEXT_NOT_FOUND: 'The text was not there.',
  TEXT_STILL_THERE: 'The text was still there.',
  FIELD_VALUE_DIFFERENT: 'The field held something else.',
  LABEL_NOT_FOUND: 'Nothing on the page has this name.',
  FIELD_NOT_FOUND: 'No field has this name.',
  FIELD_NOT_UNIQUE: 'More than one field has this name.',
  FIELD_NOT_EDITABLE: 'The field cannot be changed.',
  OPTION_NOT_FOUND: 'The list does not have this option.',
  BUTTON_NOT_FOUND: 'No button or link has this name.',
  BUTTON_NOT_UNIQUE: 'More than one button or link has this name.',
  BUTTON_DISABLED: 'The button is switched off.',
  CONTROL_COVERED: 'Something on the page covers it.',
  CONTROL_DID_NOT_CHANGE: 'It did not change.',
  PAGE_NOT_FOUND: 'The project has no such page.',
  PAGE_LEFT_PROJECT: 'The page tried to leave the project.',
  PAGE_STOPPED_RESPONDING: 'The page stopped responding.',
};
export const failureWords = (code: string | null) =>
  failures[code ?? ''] ?? 'It failed with the code ' + code + '.';
const problems: Readonly<Record<string, string>> = {
  FIRST_PAGE_MISSING: 'The project has no index.html',
  OUTSIDE_RESOURCE: 'uses something from outside the project',
  FILE_MISSING: 'refers to a file that does not exist',
  JSON_INVALID: 'is not valid JSON',
  BASE_TAG_NOT_SUPPORTED: 'uses a base tag, which cannot be tested',
  JAVASCRIPT_INVALID: 'has a mistake that stops the code from being read',
};
export const problemWords = (p: { code: string; file: string; reference: string }) =>
  p.code === 'FIRST_PAGE_MISSING'
    ? problems[p.code] + '.'
    : `${p.file} ${problems[p.code] ?? p.code}${p.reference ? ': ' + p.reference : ''}.`;

const stages: Readonly<Record<string, string>> = {
  START: 'The container started',
  SECURITY: 'Checking that the container is closed',
  BUILD: 'Checking the files',
  SANDBOX: 'Checking the browser protection',
  TESTS: 'Doing the tests',
  COMPLETE: 'Removing the container',
};
export const stageWords = (stage: string | null) =>
  stages[stage ?? ''] ?? 'Starting a new container';

export function runWords(r: TestRun): string {
  if (r.state === 'Running') return stageWords(r.stage) + '.';
  if (r.state === 'Interrupted') return 'This run was stopped. It gave no result.';
  if (r.status === 'CHECKS_PASSED_NOT_VERIFIED')
    return `All ${r.results.length} tests passed. That says these steps work, not that the project has no other mistakes.`;
  if (r.status === 'TESTS_FAILED') {
    const failed = r.results.filter((x) => !x.passed).length;
    return `${failed} of ${r.results.length} tests failed.`;
  }
  if (r.status === 'BUILD_FAILED') return 'The files have a mistake, so no test could start.';
  return (
    'The check could not be done, so this says nothing about the project.' +
    (r.reason ? ' Code: ' + r.reason + '.' : '') +
    (r.containerRemoved || !r.containerId
      ? ''
      : ' The container may still exist. Run “node tools/m4/windows_pilot_lifecycle_qualification.mjs --recover”.')
  );
}

export type Draft = { included: boolean; test: TestCase };
export const draftOf = (tests: readonly TestCase[]): Draft[] =>
  tests.map((test) => ({ included: true, test }));
export const changeStep = (
  test: TestCase,
  index: number,
  change: Partial<Pick<TestStep, 'target' | 'value'>>,
): TestCase => ({
  ...test,
  steps: test.steps.map((s, i) => (i === index ? { ...s, ...change } : s)),
});
/** The exact tests the owner approves. The app decides itself where a test came from. */
export const approvedTests = (draft: readonly Draft[]) =>
  draft
    .filter((d) => d.included)
    .map(({ test }) => ({
      id: test.id,
      title: test.title,
      source: { kind: test.sourceKind, reference: test.requirement },
      steps: test.steps,
    }));

const reasons: Readonly<Record<string, string>> = {
  BUSY: 'Another list or test run is still going. Try again when it has finished.',
  EXECUTION_UNAVAILABLE: 'This version of the code may not run.',
  DOCKER_CHECK_REQUIRED: 'Docker has to pass its safety check again first.',
  SOURCE_SCOPE_CHANGED: 'The code or the tests changed since you opened this. Read it again.',
  STALE_REVISION: 'The test list changed since you opened this. Read it again.',
  INVALID_INPUT:
    'A step is not complete. Each test ends with something to see, and names and texts have no space at the start or end.',
  LOCAL_MODEL_UNAVAILABLE: 'The local model could not be used. Check that Ollama is running.',
  MODEL_NOT_INSTALLED: 'The model chosen for the QA Engineer is not installed on this computer.',
  LOCAL_MODEL_NOT_LOADED:
    'The local model could not be loaded. There may be too little free memory.',
  MODEL_OUTPUT_REJECTED: 'The model gave no list that follows the rules. You can try again.',
};
export const reasonWords = (code: string | null) =>
  code === null ? 'It was stopped.' : (reasons[code] ?? 'It stopped with the code ' + code + '.');
