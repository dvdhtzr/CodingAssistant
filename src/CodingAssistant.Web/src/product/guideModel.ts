import { record, text } from './planningModel.ts';
import { date, digest, flag, id, nullable, rows } from './engineeringModel.ts';
import { safeInteger, validId } from './model.ts';
import { importedPath, importedRepository, importRequest } from './importModel.ts';

const roles = ['Web', 'Program', 'Tests', 'Library'] as const;
const outlooks = ['NothingFound', 'NotYet', 'Partly', 'Possible'] as const;
const runNote = (raw: unknown) => {
  const n = record(raw);
  return {
    stops: flag(n.stops),
    text: text(n.text, 400),
    path: importedPath(n.path),
    line: safeInteger(n.line, 1),
  };
};
export type RunNote = ReturnType<typeof runNote>;
const command = (raw: unknown) => nullable(raw ?? null, (c) => text(c, 400));
function runPlan(raw: unknown) {
  const r = record(raw),
    outlook = outlooks.find((o) => o === r.outlook),
    parts = rows(r.parts, 40, (value) => {
      const p = record(value),
        role = roles.find((x) => x === p.role);
      if (!role) throw Error('Unknown part role');
      return {
        name: text(p.name, 200),
        role,
        tool: text(p.tool, 200),
        packages: safeInteger(p.packages),
        build: command(p.build),
        test: command(p.test),
        start: command(p.start),
        port: nullable(p.port ?? null, (x) => safeInteger(x, 1)),
        notes: rows(p.notes, 10, runNote),
        path: importedPath(p.path),
        line: safeInteger(p.line, 1),
      };
    }),
    totalParts = safeInteger(r.totalParts);
  if (!outlook || totalParts < parts.length) throw Error('Invalid run plan');
  return { outlook, totalParts, parts, notes: rows(r.notes, 20, runNote) };
}
export type RunPlan = ReturnType<typeof runPlan>;
export type RunPart = RunPlan['parts'][number];

export const roleWords: Readonly<Record<RunPart['role'], string>> = {
  Web: 'Opens in a browser',
  Program: 'Program',
  Tests: 'Tests',
  Library: 'Used by the other parts',
};
export const outlookWords: Readonly<Record<RunPlan['outlook'], string>> = {
  Possible: 'Nothing was found that would stop this project from running in Docker.',
  Partly: 'Some parts could run in Docker, others not yet.',
  NotYet: 'This project can’t run in Docker yet. The reasons are below.',
  NothingFound: 'The app found no part that can be started or tested.',
};

/** What the owner pasted. `commitSha` is null when the address names a project but no exact commit. */
export function githubAddress(pasted: string) {
  const match =
    /^(https:\/\/github\.com\/[^/\s]+\/[^/\s]+?)(?:\/(?:commit|tree)\/([^/\s]+))?\/?$/.exec(
      pasted.trim(),
    );
  if (!match) return null;
  try {
    const { repositoryUrl } = importRequest(match[1], '0'.repeat(40));
    const named = match[2] ?? null;
    return {
      repositoryUrl,
      name: repositoryUrl.slice('https://github.com/'.length),
      commitSha: named && /^[a-f0-9]{40}$/.test(named) ? named : null,
      branch: named && !/^[a-f0-9]{40}$/.test(named) ? named : null,
    };
  } catch {
    return null;
  }
}

export function openedProject(
  raw: unknown,
  asked: { repositoryUrl?: unknown; commitSha?: unknown },
) {
  const r = record(raw);
  if (!validId(r.projectId)) throw Error('Invalid project identity');
  const saved = importedRepository(r.import, r.projectId);
  if (saved.repositoryUrl !== asked.repositoryUrl || saved.commitSha !== asked.commitSha)
    throw Error('Another commit was opened');
  return { projectId: r.projectId, import: saved };
}

const located = (raw: unknown) => {
  const f = record(raw);
  return {
    name: text(f.name, 200),
    detail: text(f.detail, 400),
    path: importedPath(f.path),
    line: safeInteger(f.line, 1),
  };
};
export type LocatedFact = ReturnType<typeof located>;
const factList = (raw: unknown) => {
  const f = record(raw),
    items = rows(f.items, 200, located),
    total = safeInteger(f.total);
  if (total < items.length) throw Error('Wrong fact count');
  return { total, items };
};
export type FactList = ReturnType<typeof factList>;

const kinds = ['Purpose', 'Structure', 'Changes', 'Questions'];
const statuses = ['Running', 'Completed', 'Failed', 'Interrupted'] as const;
const section = (raw: unknown) => {
  const s = record(raw);
  return {
    kind: text(s.kind, 40),
    heading: text(s.heading, 80),
    answered: flag(s.answered),
    leftOut: safeInteger(s.leftOut),
    statements: rows(s.statements, 8, (value) => {
      const x = record(value),
        startLine = safeInteger(x.startLine, 1);
      return {
        text: text(x.text, 400),
        path: importedPath(x.path),
        startLine,
        endLine: safeInteger(x.endLine, startLine),
      };
    }),
  };
};
export type GuideSection = ReturnType<typeof section>;

export function guidePage(raw: unknown, project: string, importId: string) {
  const p = record(raw),
    facts = record(p.facts),
    saved = importedRepository(p.import, project);
  if (saved.id !== importId) throw Error('Wrong guide import');
  return {
    import: { ...saved, sourceRevision: digest(saved.sourceRevision) },
    facts: {
      files: safeInteger(facts.files),
      lines: safeInteger(facts.lines),
      languages: rows(facts.languages, 60, (value) => {
        const l = record(value);
        return { name: text(l.name, 60), files: safeInteger(l.files), lines: safeInteger(l.lines) };
      }),
      projects: factList(facts.projects),
      entryPoints: factList(facts.entryPoints),
      dependencies: factList(facts.dependencies),
      tests: factList(facts.tests),
      automation: factList(facts.automation),
      documents: factList(facts.documents),
    },
    run: runPlan(p.run),
    leftOut: rows(p.leftOut, 100, (d) => text(d, 400)),
    guide: nullable(p.guide, (value) => {
      const g = record(value),
        status = statuses.find((s) => s === g.status),
        sections = rows(g.sections, kinds.length, section);
      if (!status) throw Error('Unknown guide status');
      if (sections.some((s, i) => s.kind !== kinds[i])) throw Error('Guide parts out of order');
      return {
        id: id(g.id),
        status,
        errorCode: nullable(g.errorCode ?? null, (e) => text(e, 80)),
        model: text(g.model, 160),
        updatedUtc: date(g.updatedUtc),
        sections,
      };
    }),
    sectionCount: safeInteger(p.sectionCount, 1),
  };
}
export type GuidePage = ReturnType<typeof guidePage>;

export const placeWords = (path: string, start: number, end: number) =>
  path + (start === end ? ', line ' + start : ', lines ' + start + ' to ' + end);

const parts = ['What it does', 'How it is built up', 'Where to change what', 'Open questions'];
/** The part being written now, in the owner's words. */
export const writing = (done: number) =>
  `Writing part ${Math.min(done + 1, parts.length)} of ${parts.length}: ${parts[Math.min(done, parts.length - 1)]}`;

export function guideSteps(guide: GuidePage['guide']) {
  const done = guide?.status === 'Completed';
  return [
    { name: 'Open', state: 'Done' },
    { name: 'Facts', state: 'Done' },
    { name: 'Guide', state: done ? 'Done' : 'Now' },
  ];
}

const reasons: Readonly<Record<string, string>> = {
  ATLAS_IMPORT_INPUT_INVALID:
    'This is not the address of one exact commit in a public GitHub project.',
  ATLAS_REPOSITORY_NOT_ACCESSIBLE:
    'GitHub has no public project or commit at this address. Check it, and that the project is public.',
  ATLAS_NEWEST_COMMIT_UNKNOWN:
    'GitHub did not say which version is the newest. Try again later, or paste the address of one commit.',
  ATLAS_REPOSITORY_DOWNLOAD_FAILED: 'The download from GitHub did not finish. You can try again.',
  ATLAS_ARCHIVE_SIZE_INVALID: 'This project is larger than the app can read (16 MB packed).',
  ATLAS_ARCHIVE_ENTRY_LIMIT: 'This project has more files than the app can read.',
  ATLAS_ARCHIVE_EXPANSION_LIMIT: 'This project is larger than the app can read.',
  ATLAS_GRAPH_SIZE_LIMIT: 'This project is larger than the app can read.',
  LOCAL_MODEL_UNAVAILABLE:
    'The local model could not be used. Check that Ollama is running and that the model is still installed.',
  MODEL_NOT_INSTALLED:
    'The model chosen for the Solution Architect is not installed on this computer.',
  LOCAL_MODEL_NOT_LOADED:
    'The local model could not be loaded. There may be too little free memory.',
  MODEL_OUTPUT_REJECTED: 'The model gave no answer that the app could check.',
  BUSY: 'Other work is already running. Try again when it has finished.',
};
/** A saved code in plain words. An unknown code is still shown, so it can be looked up. */
export const reasonWords = (code: string | null) =>
  code === null ? 'It was stopped.' : (reasons[code] ?? 'It stopped with the code ' + code + '.');
