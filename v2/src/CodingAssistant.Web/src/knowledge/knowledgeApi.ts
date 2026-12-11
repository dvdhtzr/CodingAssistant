import { ApiError, projectPath, sessionToken } from '../shared/api';

export type Source = { sourceId: string; version: number; title: string; sourceSha256: string; approvalSha256: string;
  model: string; modelDigest: string; authorized: boolean; indexState: string; indexSha256: string | null; provenanceJson?: string | null };
export type Selection = Pick<Source, 'sourceId' | 'version' | 'approvalSha256'>;
export type Citation = Selection & { title: string; sourceSha256: string; indexSha256: string; offset: number; textSha256: string;
  text: string; similarity: number };
export type SearchResult = { querySha256: string; model: string; modelDigest: string; queryLeaseId: string; citations: Citation[] };
export type Decision = { topic: string; revision: number; proposalSha256: string; status: string; rationale: string;
  recommendedOptionId: string; options: { id: string; label: string; benefit: string; tradeoff: string }[] };
export type Usage = { kind: string; referenceId: string; sourceSha256: string; model: string; payload: Record<string, unknown> };
export type SourcePreview = { preview: { confirmation: string; approvalSha256: string; sourceSha256: string; version: number; chunkCount: number }; modelDigest: string };
export type Preview = { confirmation: string; querySha256?: string; model?: string; modelDigest?: string;
  architectModel?: string; architectModelDigest?: string; search?: { model: string; modelDigest: string; querySha256: string } };
export type Operation = 'sources/approve' | 'sources/revoke' | 'index' | 'search' | 'architecture/recommend';
type Path = Operation | 'sources/preview' | 'sources/revoke-preview' | 'index/preview' | 'search/preview' | 'architecture/preview';

export const selectionOf = (s: Source): Selection => ({ sourceId: s.sourceId, version: s.version, approvalSha256: s.approvalSha256 });
export const newId = () => crypto.randomUUID().replaceAll('-', '');
export const knowledgePath = (id: string) => projectPath(id) + '/knowledge';
const paths: readonly Path[] = ['sources/approve', 'sources/revoke', 'index', 'search', 'architecture/recommend',
  'sources/preview', 'sources/revoke-preview', 'index/preview', 'search/preview', 'architecture/preview'];

// No automatic mutation or inference retry, even after 401 or lost response.
export async function post<T>(project: string, path: Path, body: object, signal: AbortSignal): Promise<T> {
  if (!paths.includes(path)) throw new Error('Invalid knowledge operation');
  const json = JSON.stringify(body);
  if (new TextEncoder().encode(json).length > 16 * 1024) throw new Error('Request exceeds local API limit');
  const token = await sessionToken();
  const response = await fetch(knowledgePath(project) + '/' + path, {
    method: 'POST', credentials: 'omit', cache: 'no-store', signal,
    headers: { Authorization: 'Bearer ' + token, 'Content-Type': 'application/json', 'X-CodingAssistant-Client': 'knowledge-workspace' },
    body: json,
  });
  if (!response.ok) throw new ApiError(response.status);
  return (response.status === 204 ? undefined : await response.json()) as T;
}

const prefix: Record<Operation, string> = {
  'sources/approve': 'APPROVE KNOWLEDGE ', 'sources/revoke': 'REVOKE KNOWLEDGE ', index: 'INDEX KNOWLEDGE ',
  search: 'SEARCH KNOWLEDGE ', 'architecture/recommend': 'RECOMMEND WITH KNOWLEDGE ',
};
export function requireConfirmation(operation: Operation, confirmation: string): string {
  const start = prefix[operation];
  if (!confirmation?.startsWith(start) || !/^[a-f0-9]{64}$/.test(confirmation.slice(start.length)))
    throw new Error('Invalid confirmation preview');
  return confirmation;
}
