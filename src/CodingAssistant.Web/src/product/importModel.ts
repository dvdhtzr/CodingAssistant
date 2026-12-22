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
