import { ApiError, projectPath, sessionToken } from '../shared/api';

export type Source = {
  sourceId: string;
  version: number;
  title: string;
  sourceSha256: string;
  approvalSha256: string;
  model: string;
  modelDigest: string;
  authorized: boolean;
  indexState: string;
  indexSha256: string | null;
  provenanceJson?: string | null;
};
export type Selection = Pick<Source, 'sourceId' | 'version' | 'approvalSha256'>;
export type Citation = Selection & {
  title: string;
  sourceSha256: string;
  indexSha256: string;
  offset: number;
  textSha256: string;
  text: string;
  similarity: number;
  documentation?: {
    authority: string;
    language: string;
    documentVersion: string;
    canonicalUrl: string;
    snapshotSha256: string;
    framework?: string | null;
    frameworkVersion?: string | null;
    profileId?: string | null;
    profileSha256?: string | null;
    registrySha256?: string | null;
  };
};
export type SearchResult = {
  querySha256: string;
  model: string;
  modelDigest: string;
  queryLeaseId: string;
  citations: Citation[];
  diagnostics?: {
    rankingProtocol: string;
    language: string | null;
    languageVersion: string | null;
    framework: string | null;
    frameworkVersion: string | null;
    sourceCount: number;
    candidateCount: number;
    resultCount: number;
    contextCharacters: number;
    documentationFilterApplied: boolean;
  };
};
export type Decision = {
  topic: string;
  revision: number;
  proposalSha256: string;
  status: string;
  rationale: string;
  recommendedOptionId: string;
  options: { id: string; label: string; benefit: string; tradeoff: string }[];
};
export type Usage = {
  kind: string;
  referenceId: string;
  sourceSha256: string;
  model: string;
  payload: Record<string, unknown>;
};
export type EvaluationReport = {
  reportId: string;
  corpusId: string;
  corpusRevision: number;
  corpusSha256: string;
  reportSha256: string;
  recordedAt: string;
  scores: {
    caseId: string;
    recallAtK: number;
    precisionAtK: number;
    meanReciprocalRank: number;
    versionCorrectness: number;
    authorityCorrectness: number;
    citationCoverage: number;
    frameworkCorrectness?: number;
  }[];
};
export type EvaluationCorpusManifest = {
  corpusId: string;
  revision: number;
  corpusSha256: string;
  registrySha256: string;
  caseCount: number;
  languages: string[];
  caseKinds: string[];
  frameworks: string[];
  profiles: string[];
};
export type EvaluationPairPlanSnapshot = {
  plan: {
    planId: string;
    corpusSha256: string;
    corpusRevision: number;
    modelDigest: string;
    task: string;
    characterBudget: number;
    caseIds: string[];
  };
  state: 'Draft' | 'Approved';
  approvedUtc: string | null;
  planSha256: string;
  confirmation: string;
};
export type SourcePreview = {
  preview: {
    confirmation: string;
    approvalSha256: string;
    sourceSha256: string;
    version: number;
    chunkCount: number;
  };
  modelDigest: string;
};
export type Preview = {
  confirmation: string;
  querySha256?: string;
  model?: string;
  modelDigest?: string;
  architectModel?: string;
  architectModelDigest?: string;
  search?: { model: string; modelDigest: string; querySha256: string };
};
export type DocumentationSelection = {
  language: string;
  version: string;
  purpose: string;
  chosen: {
    sourceId: string;
    version: number;
    approvalSha256: string;
    title: string;
    canonicalUrl: string;
    documentVersion: string;
    authority: string;
    stability: string;
    exactVersion: boolean;
    profileId: string;
    profileVersion: number;
    profileSha256: string;
    snapshotSha256: string;
  }[];
  skipped: { sourceId: string; reason: string }[];
  empty: boolean;
  nearestOnly: boolean;
  recordedEventSequence: number;
  framework: string | null;
  frameworkVersion: string | null;
};
export type RoleOperation =
  | 'requirements/draft'
  | 'plan/generate'
  | 'engineering/start'
  | 'lead-review/start'
  | 'qa-review/start';
export type Operation =
  | 'sources/approve'
  | 'sources/revoke'
  | 'index'
  | 'search'
  | 'architecture/recommend'
  | RoleOperation;
export const rolePreviews = {
  'requirements/draft': 'requirements/preview',
  'plan/generate': 'plan/preview',
  'engineering/start': 'engineering/preview',
  'lead-review/start': 'lead-review/preview',
  'qa-review/start': 'qa-review/preview',
} as const;
export const isJobOperation = (op: Operation) =>
  op === 'engineering/start' || op === 'lead-review/start' || op === 'qa-review/start';
export function confirmedBody(
  operation: Operation,
  body: Record<string, unknown>,
  confirmation: string,
) {
  return isJobOperation(operation)
    ? { ...body, knowledge: { ...(body.knowledge as object), confirmation } }
    : { ...body, confirmation };
}
type Path =
  | Operation
  | 'sources/preview'
  | 'sources/revoke-preview'
  | 'index/preview'
  | 'search/preview'
  | 'architecture/preview'
  | (typeof rolePreviews)[RoleOperation];

export const selectionOf = (s: Source): Selection => ({
  sourceId: s.sourceId,
  version: s.version,
  approvalSha256: s.approvalSha256,
});
export const newId = () => crypto.randomUUID().replaceAll('-', '');
export const knowledgePath = (id: string) => projectPath(id) + '/knowledge';

export async function setProjectLanguageTarget(
  project: string,
  body: object,
  signal: AbortSignal,
): Promise<void> {
  const token = await sessionToken();
  const response = await fetch(projectPath(project) + '/language-target', {
    method: 'PUT',
    credentials: 'omit',
    cache: 'no-store',
    signal,
    headers: {
      Authorization: 'Bearer ' + token,
      'Content-Type': 'application/json',
      'X-CodingAssistant-Client': 'knowledge-workspace',
    },
    body: JSON.stringify(body),
  });
  if (!response.ok) {
    let code: string | null = null;
    try {
      const value: unknown = await response.json();
      if (
        value !== null &&
        typeof value === 'object' &&
        'error' in value &&
        typeof value.error === 'string' &&
        /^[A-Z0-9_]{3,80}$/.test(value.error)
      )
        code = value.error;
    } catch {
      // Keep the bounded HTTP status when the host returned no error envelope.
    }
    throw new ApiError(response.status, code);
  }
}

export async function setProjectFrameworkTarget(
  project: string,
  body: object,
  signal: AbortSignal,
): Promise<void> {
  const token = await sessionToken();
  const response = await fetch(projectPath(project) + '/framework-target', {
    method: 'PUT',
    credentials: 'omit',
    cache: 'no-store',
    signal,
    headers: {
      Authorization: 'Bearer ' + token,
      'Content-Type': 'application/json',
      'X-CodingAssistant-Client': 'knowledge-workspace',
    },
    body: JSON.stringify(body),
  });
  if (!response.ok) {
    let code: string | null = null;
    try {
      const value: unknown = await response.json();
      if (
        value !== null &&
        typeof value === 'object' &&
        'error' in value &&
        typeof value.error === 'string' &&
        /^[A-Z0-9_]{3,80}$/.test(value.error)
      )
        code = value.error;
    } catch {
      // Keep the bounded HTTP status when the host returned no error envelope.
    }
    throw new ApiError(response.status, code);
  }
}
const paths: readonly Path[] = [
  'sources/approve',
  'sources/revoke',
  'index',
  'search',
  'architecture/recommend',
  'sources/preview',
  'sources/revoke-preview',
  'index/preview',
  'search/preview',
  'architecture/preview',
  ...(Object.keys(rolePreviews) as RoleOperation[]),
  ...Object.values(rolePreviews),
];

// No automatic mutation or inference retry, even after 401 or lost response.
export async function post<T>(
  project: string,
  path: Path,
  body: object,
  signal: AbortSignal,
): Promise<T> {
  if (!paths.includes(path)) throw new Error('Invalid knowledge operation');
  const json = JSON.stringify(body);
  if (new TextEncoder().encode(json).length > 16 * 1024)
    throw new Error('Request exceeds local API limit');
  const token = await sessionToken();
  if (signal.aborted) throw new DOMException('Cancelled', 'AbortError');
  const response = await fetch(knowledgePath(project) + '/' + path, {
    method: 'POST',
    credentials: 'omit',
    cache: 'no-store',
    signal,
    headers: {
      Authorization: 'Bearer ' + token,
      'Content-Type': 'application/json',
      'X-CodingAssistant-Client': 'knowledge-workspace',
    },
    body: json,
  });
  if (!response.ok) throw new ApiError(response.status);
  return (response.status === 204 ? undefined : await response.json()) as T;
}

const prefix: Record<Operation, string> = {
  'sources/approve': 'APPROVE KNOWLEDGE ',
  'sources/revoke': 'REVOKE KNOWLEDGE ',
  index: 'INDEX KNOWLEDGE ',
  search: 'SEARCH KNOWLEDGE ',
  'architecture/recommend': 'RECOMMEND WITH KNOWLEDGE ',
  'requirements/draft': 'SEARCH ROLE KNOWLEDGE ',
  'plan/generate': 'SEARCH ROLE KNOWLEDGE ',
  'engineering/start': 'APPROVE ROLE KNOWLEDGE JOB ',
  'lead-review/start': 'APPROVE ROLE KNOWLEDGE JOB ',
  'qa-review/start': 'APPROVE ROLE KNOWLEDGE JOB ',
};
export function requireConfirmation(operation: Operation, confirmation: string): string {
  const start = prefix[operation];
  if (!confirmation?.startsWith(start) || !/^[a-f0-9]{64}$/.test(confirmation.slice(start.length)))
    throw new Error('Invalid confirmation preview');
  return confirmation;
}
