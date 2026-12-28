import { ApiError, getJson, projectPath, sessionToken } from '../shared/api';
import { route, type Call } from './documentationModel';

export type DocumentationProfileView = {
  profileId: string;
  profileVersion: number;
  profileSha256: string;
  registrySha256: string;
  language: string;
  framework: string | null;
  frameworkVersion: string | null;
  host: string;
  title: string;
  authority: string;
  stability: string;
  license: string;
  versions: string[];
  pathPrefixes: string[];
  maximumPagesPerFetch: number;
};
export type StagedPassage = {
  id: string;
  profileId: string;
  canonicalUrl: string;
  documentVersion: string;
  authority: string;
  headingPath: string[];
  title: string;
  text: string;
  ordinal: number;
  bytes: number;
  contentSha256: string;
  retrievedUtc: string;
};
export type SourceAllowance = {
  origin: string;
  authorized: number;
  maximumAuthorized: number;
  versions: number;
  maximumVersions: number;
};
export type StagedList = {
  staged: StagedPassage[];
  held: number;
  maximumStaged: number;
  allowance: SourceAllowance;
};
export type ReadResult = {
  pagesRead: number;
  passagesStaged: number;
  alreadyStaged: number;
  readEventSequence: number;
  readEventSha256: string;
};

export const documentationPath = (project: string) =>
  projectPath(project) + '/knowledge/documentation';

// No automatic retry of a mutation, as everywhere else the owner's approval is involved.
export async function send<T>(
  project: string,
  call: Call,
  body: object | null,
  signal: AbortSignal,
): Promise<T> {
  const { path, method } = route(call);
  const json = body === null ? null : JSON.stringify(body);
  if (json !== null && new TextEncoder().encode(json).length > 16 * 1024)
    throw new Error('Request exceeds local API limit');
  const token = await sessionToken();
  if (signal.aborted) throw new DOMException('Cancelled', 'AbortError');
  const response = await fetch(documentationPath(project) + path, {
    method,
    credentials: 'omit',
    cache: 'no-store',
    signal,
    headers: {
      Authorization: 'Bearer ' + token,
      'X-CodingAssistant-Client': 'knowledge-workspace',
      ...(json === null ? {} : { 'Content-Type': 'application/json' }),
    },
    ...(json === null ? {} : { body: json }),
  });
  if (!response.ok) throw new ApiError(response.status);
  return (response.status === 204 ? undefined : await response.json()) as T;
}

export const readProfiles = (project: string, signal: AbortSignal) =>
  getJson<DocumentationProfileView[]>(documentationPath(project) + '/profiles', signal);

export const readStaged = (project: string, signal: AbortSignal) =>
  getJson<StagedList>(documentationPath(project) + '/staged', signal);

export { addressesOf, requireApproval } from './documentationModel';
export type { Call } from './documentationModel';
