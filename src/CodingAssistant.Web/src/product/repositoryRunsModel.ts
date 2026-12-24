import { record, text } from './planningModel.ts';
import { date, digest, flag, id, nullable, rows } from './engineeringModel.ts';
import { safeInteger } from './model.ts';
import { reasonWords } from './guideModel.ts';

const oneOf = <T extends string>(values: readonly T[], raw: unknown): T => {
  const found = values.find((v) => v === raw);
  if (!found) throw Error('Unknown saved value');
  return found;
};
const kinds = ['Safety', 'Download', 'Build', 'Test', 'Start'] as const;
const count = (raw: unknown) => nullable(raw ?? null, (v) => safeInteger(v));

/** What a browser in a container saw. The picture is shown as an image only, so it must be a JPEG. */
const seen = (raw: unknown) => {
  const p = record(raw);
  return {
    status: safeInteger(p.status),
    title: p.title === '' ? '' : text(p.title, 200),
    jpeg: nullable(p.jpeg ?? null, (v) => {
      const image = text(v, 210_000);
      if (!/^\/9j\/[A-Za-z0-9+/]*={0,2}$/.test(image)) throw Error('Not a picture');
      return image;
    }),
  };
};

const step = (raw: unknown) => {
  const s = record(raw);
  return {
    kind: oneOf(kinds, s.kind),
    part: s.part === '' ? '' : text(s.part, 300),
    status: oneOf(['Passed', 'Failed', 'TimedOut', 'Skipped'] as const, s.status),
    seconds: safeInteger(s.seconds),
    output: s.output === '' ? '' : text(s.output, 13_000),
    passed: count(s.passed),
    failed: count(s.failed),
    skipped: count(s.skipped),
    failedTests: rows(s.failedTests, 20, (t) => text(t, 200)),
    page: nullable(s.page ?? null, seen),
  };
};
export type RunStep = ReturnType<typeof step>;

const run = (raw: unknown) => {
  const r = record(raw);
  return {
    id: id(r.id),
    sourceSha256: digest(r.sourceSha256),
    state: oneOf(['Running', 'Recorded', 'Interrupted'] as const, r.state),
    step: nullable(r.step ?? null, (v) => oneOf(kinds, v)),
    stepPart: r.stepPart ? text(r.stepPart, 300) : '',
    outcome: nullable(r.outcome ?? null, (v) => oneOf(['Passed', 'Failed', 'Blocked'] as const, v)),
    reason: nullable(r.reason ?? null, (v) => text(v, 90)),
    containersRemoved: flag(r.containersRemoved),
    startedUtc: date(r.startedUtc),
    steps: rows(r.steps, 60, step),
  };
};
export type RepositoryRun = ReturnType<typeof run>;

export function repositoryRunPage(raw: unknown, importId: string) {
  const p = record(raw);
  if (p.importId !== importId) throw Error('Wrong import');
  return {
    sourceRevision: digest(p.sourceRevision),
    /** The version the owner may start; null while it is not allowed. */
    sourceSha256: nullable(p.sourceSha256 ?? null, digest),
    dockerReady: flag(p.dockerReady),
    parts: rows(p.parts, 12, (value) => {
      const part = record(value);
      return {
        name: text(part.name, 300),
        build: flag(part.build),
        test: flag(part.test),
        start: flag(part.start),
      };
    }),
    runs: rows(p.runs, 5, run),
  };
}
export type RepositoryRunPage = ReturnType<typeof repositoryRunPage>;

export const runningRun = (page: RepositoryRunPage | null) =>
  page?.runs.find((r) => r.state === 'Running') ?? null;

/** Why nothing can be started now, or null when the owner can start a run. */
export function notStartable(page: RepositoryRunPage): string | null {
  if (page.sourceSha256 === null)
    return 'Code from GitHub runs only after you allowed that exact version. This version is not allowed, so there is nothing to start. You can still read it here.';
  if (page.parts.length === 0) return 'The app found no part that it can build in a container.';
  if (!page.dockerReady)
    return 'Docker has not passed its safety check, or was updated since. Run scripts\\windows\\Test-DockerSafety.ps1 first.';
  return null;
}

export const partWords = (p: RepositoryRunPage['parts'][number]) =>
  p.name +
  ': ' +
  [p.build && 'build', p.test && 'test', p.start && 'start']
    .filter(Boolean)
    .join(', ')
    .replace(/, (\w+)$/, ' and $1');

const doing = {
  Safety: 'Checking that the containers are closed',
  Download: 'Downloading packages for',
  Build: 'Building',
  Test: 'Testing',
  Start: 'Starting',
} as const;
export const progressWords = (r: RepositoryRun) =>
  r.step === null
    ? 'Getting the files of this version from GitHub.'
    : (doing[r.step] + ' ' + r.stepPart).trim() + '.';

const blocked: Readonly<Record<string, string>> = {
  ESCAPE_NOT_BLOCKED:
    'One of the app’s own attempts to get out of a container was not blocked, so no code of the project ran.',
  CONTAINER_SETTINGS_CHANGED:
    'Docker did not create a container the way the app asked, so it was not started.',
  PACKAGE_SITES_UNREACHABLE:
    'The package sites could not be reached. Check the internet connection.',
  IMAGE_MISSING: 'An image that the containers need is not on this computer.',
  DOCKER_NOT_RUNNING: 'Docker is not running. Start Docker Desktop and try again.',
  DOCKER_NOT_LOCAL: 'Docker is set to another computer. The app uses Docker Desktop here only.',
  DOCKER_FAILED: 'Docker did not do what the app asked. You can try again.',
  DOCKER_CHECK_REQUIRED:
    'The app could not confirm that Docker is safe to use. Start Docker Desktop. If this stays, run scripts\\windows\\Test-DockerSafety.ps1.',
  CLEANUP_UNCONFIRMED:
    'The app could not confirm that every container is gone. It tries again before the next run.',
  SOURCE_SCOPE_CHANGED: 'GitHub sent other files than the version you allowed, so nothing ran.',
};
const stepNames = {
  Safety: 'The safety check',
  Download: 'The download',
  Build: 'The build',
  Test: 'The test step',
  Start: 'The start',
} as const;
export function resultWords(r: RepositoryRun): { title: string; text: string } {
  if (r.state === 'Interrupted')
    return { title: 'The run was stopped', text: 'It gave no result.' };
  if (r.outcome === 'Blocked')
    return {
      title: 'The run could not be done',
      text:
        (blocked[r.reason ?? ''] ?? reasonWords(r.reason)) +
        ' This says nothing about the project.',
    };
  const tests = r.steps.filter((s) => s.kind === 'Test'),
    sum = (pick: (s: RunStep) => number | null) => tests.reduce((n, s) => n + (pick(s) ?? 0), 0),
    passed = sum((s) => s.passed),
    failed = sum((s) => s.failed);
  const counts =
    passed + failed === 0
      ? tests.length === 0
        ? 'It has no tests that the app can run.'
        : 'The app could not read how many tests ran.'
      : failed === 0
        ? `${passed} tests passed.`
        : `${failed} of ${passed + failed} tests failed.`;
  const starts = r.steps.some((s) => s.kind === 'Start');
  if (r.outcome === 'Passed')
    return {
      title: starts
        ? passed > 0
          ? 'It builds, its tests pass and it starts'
          : 'It builds and starts'
        : passed > 0
          ? 'It builds and its tests pass'
          : 'It builds',
      text: counts,
    };
  const first = r.steps.find((s) => s.status === 'Failed' || s.status === 'TimedOut');
  return {
    title: failed > 0 ? 'Some tests fail' : 'It does not work yet',
    text: [
      first &&
        `${stepNames[first.kind]} of ${first.part} ${first.status === 'Failed' ? 'failed' : first.kind === 'Start' ? 'gave no answer' : 'took too long'}.`,
      tests.some((s) => s.status !== 'Skipped') && counts,
    ]
      .filter(Boolean)
      .join(' '),
  };
}

const kindWords = {
  Safety: 'Safety check',
  Download: 'Download',
  Build: 'Build',
  Test: 'Test',
  Start: 'Start',
};
const statusWords = {
  Passed: 'passed',
  Failed: 'failed',
  TimedOut: 'took too long',
  Skipped: 'not tried',
};
export const stepWords = (s: RunStep) =>
  [
    (kindWords[s.kind] + ' ' + s.part).trim() +
      ': ' +
      (s.kind === 'Start' && s.status === 'TimedOut' ? 'no answer' : statusWords[s.status]),
    s.passed !== null && `${s.passed} passed, ${s.failed} failed, ${s.skipped} skipped`,
    s.status !== 'Skipped' && s.seconds > 0 && s.seconds + ' s',
  ]
    .filter(Boolean)
    .join(' · ');
