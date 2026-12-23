import { record, text } from './planningModel.ts';
import { id, digest, date, rows, distinct } from './engineeringModel.ts';
import { safeInteger } from './model.ts';
export function importRequest(repositoryUrl: string, commitSha: string) {
  const match =
    /^https:\/\/github\.com\/([A-Za-z0-9][A-Za-z0-9_.-]{0,99})\/([A-Za-z0-9][A-Za-z0-9_.-]{0,99})\/?$/.exec(
      repositoryUrl.trim(),
    );
  if (!match || !/^[a-f0-9]{40}$/.test(commitSha.trim()))
    throw Error('Use a public GitHub repository URL and full lowercase commit SHA');
  const repo = match[2].endsWith('.git') ? match[2].slice(0, -4) : match[2];
  if (!repo) throw Error('Invalid repository');
  return {
    repositoryUrl: 'https://github.com/' + match[1] + '/' + repo,
    commitSha: commitSha.trim(),
  };
}
export function importedPath(raw: unknown) {
  const path = text(raw, 240);
  if (
    !path ||
    path.includes('\\') ||
    // eslint-disable-next-line no-control-regex -- control characters are what this rejects
    /[\x00-\x1f\x7f]/.test(path) ||
    path.split('/').some((p) => !p || p === '.' || p === '..') ||
    /^[A-Za-z]:/.test(path)
  )
    throw Error('Invalid imported file path');
  return path;
}
export function importedRepository(raw: unknown, project: string) {
  const r = record(raw),
    exact = importRequest(text(r.repositoryUrl, 250), text(r.commitSha, 40));
  if (r.projectId !== project || r.repositoryUrl !== exact.repositoryUrl)
    throw Error('Wrong imported repository identity');
  return {
    ...exact,
    id: id(r.id),
    projectId: project,
    sourceRevision: digest(r.sourceRevision),
    coverage: text(r.coverage, 100),
    indexedFiles: safeInteger(r.indexedFiles),
    excludedFiles: safeInteger(r.excludedFiles),
    createdUtc: date(r.createdUtc),
  };
}
export type ImportedRepository = ReturnType<typeof importedRepository>;
export function imports(raw: unknown, project: string) {
  const values = rows(raw, 4, (v) => importedRepository(v, project));
  distinct(values.map((v) => v.id));
  distinct(values.map((v) => v.repositoryUrl + '@' + v.commitSha));
  return values;
}

/// Each reason the reader can leave a file out of an import, in plain words.
const leftOutReasons: Readonly<Record<string, string>> = {
  EXCLUDED_BUILD_OR_DEPENDENCY_DIRECTORY: 'in a dependency or build output folder',
  EXCLUDED_UNSUPPORTED_FILE_TYPE: 'of a file type this reader does not read',
  EXCLUDED_OVER_FILE_LIMIT: 'past the limit of 750 files',
  EXCLUDED_TOO_LARGE: 'larger than 192 KB on its own, or past the 10 MB total',
  EXCLUDED_NOT_UTF8_TEXT: 'not UTF-8 text',
};
export function leftOut(diagnostics: readonly string[]) {
  const reasons = diagnostics.flatMap((d) => {
    const colon = d.indexOf(':'),
      code = colon < 0 ? d : d.slice(0, colon),
      reason = leftOutReasons[code];
    if (!reason || !/^[0-9]{1,7}$/.test(d.slice(colon + 1))) return [];
    const count = safeInteger(d.slice(colon + 1));
    return count > 0
      ? [{ code, count, words: count + (count === 1 ? ' file, ' : ' files, ') + reason }]
      : [];
  });
  distinct(reasons.map((r) => r.code));
  return {
    reasons,
    total: reasons.reduce((sum, r) => sum + r.count, 0),
    nothingReadable: diagnostics.includes('NO_INDEXABLE_SOURCE'),
  };
}
