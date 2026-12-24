import { record, text } from './planningModel.ts';
import { date, digest, id, nullable, rows } from './engineeringModel.ts';
import { reasonWords } from './guideModel.ts';

const statuses = ['Running', 'Proposed', 'Failed', 'Interrupted'] as const;

const change = (raw: unknown) => {
  const c = record(raw),
    status = statuses.find((s) => s === c.status);
  if (!status) throw Error('Unknown saved value');
  const patch = nullable(c.patch ?? null, (v) => text(v, 2_000_000));
  if ((status === 'Proposed') !== (patch !== null)) throw Error('Proposal without a patch');
  return {
    id: id(c.id),
    sourceRevision: digest(c.sourceRevision),
    request: text(c.request, 2000),
    status,
    errorCode: nullable(c.errorCode ?? null, (v) => text(v, 90)),
    model: text(c.model, 160),
    summary: nullable(c.summary ?? null, (v) => text(v, 600)),
    patch,
    createdUtc: date(c.createdUtc),
  };
};
export type ProjectChange = ReturnType<typeof change>;

export function projectChanges(raw: unknown, importId: string): ProjectChange[] {
  const page = record(raw);
  if (page.importId !== importId) throw Error('Wrong import');
  return rows(page.changes, 10, change);
}

export type PatchLine = { kind: 'added' | 'removed' | 'same' | 'place'; text: string };
export type PatchFile = { path: string; isNew: boolean; lines: PatchLine[] };

/** The patch as files and lines to read. It is the same text that is downloaded. */
export function patchFiles(patch: string): PatchFile[] {
  const files: PatchFile[] = [];
  let left = 0,
    right = 0;
  for (const line of patch.split('\n')) {
    const file = files.at(-1);
    // Inside a hunk a line that looks like a header is the project's own text.
    if (left > 0 || right > 0) {
      const mark = line[0];
      if (mark === '\\') continue;
      if (mark !== '+') left--;
      if (mark !== '-') right--;
      file!.lines.push({
        kind: mark === '+' ? 'added' : mark === '-' ? 'removed' : 'same',
        text: line.slice(1).replace(/\r$/, ''),
      });
      continue;
    }
    const hunk = /^@@ -\d+,(\d+) \+(\d+),(\d+) @@$/.exec(line);
    if (hunk && file) {
      left = Number(hunk[1]);
      right = Number(hunk[3]);
      file.lines.push({ kind: 'place', text: 'From line ' + hunk[2] });
    } else if (line.startsWith('+++ b/'))
      files.push({ path: line.slice(6), isNew: false, lines: [] });
    else if (line === '--- /dev/null') files.push({ path: '', isNew: true, lines: [] });
  }
  // A new file has two headers; the second one carries its name.
  return files.flatMap((f, i) =>
    f.path === '' ? [] : [{ ...f, isNew: i > 0 && files[i - 1]!.path === '' }],
  );
}

export const changeReason = (code: string | null) =>
  code === 'MODEL_OUTPUT_REJECTED'
    ? 'The model gave no change that fits the code. Describe it more exactly, for example with the name of the page or file.'
    : code === 'MODEL_NOT_INSTALLED'
      ? 'The model chosen for the Software Engineer is not installed on this computer.'
      : reasonWords(code);
