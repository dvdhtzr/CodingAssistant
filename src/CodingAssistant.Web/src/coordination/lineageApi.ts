import { ApiError, projectPath, sessionToken } from '../shared/api';

export type LineageRequest = {
  authorizationId: string;
  proposalId: string;
  proposalSha256: string;
  triageSha256: string;
  triageRevision: number;
  paths: string[];
  maxAdmissions: number;
  allowInScopeAdditionalConcerns: boolean;
};
export type Preview = {
  approvalSha256: string;
  approval: {
    proposalId: string;
    proposalSha256: string;
    triageSha256: string;
    triageRevision: number;
    scope: {
      root: {
        grantId: string;
        sessionId: string;
        allowedPaths: string[];
        source: { projectId: string | { value: string }; runId: string; sourceSha256: string };
      };
      maxAdmissions: number;
      allowInScopeAdditionalConcerns?: boolean;
    };
  };
};
export type LineageStatus = Preview & {
  revision: number;
  current: boolean;
  canAdmitFirstRepair: boolean;
  automaticContinuationEnabled: boolean;
  revokedUtc: string | null;
  refusal: string | null;
  admissions: { number: number; jobId: string; childRunId: string }[];
  convergence: { state: string; remainingAdmissions: number; reason: string | null } | null;
  verified: boolean;
  executionEnabled: boolean;
  sourceWriteAuthorized: boolean;
};
export const validId = (id: string) => /^[a-f0-9]{32}$/.test(id);
const validHash = (hash: string) => /^[a-f0-9]{64}$/.test(hash);
export const confirmationFor = (hash: string) => 'AUTHORIZE LINEAGE REPAIR ' + hash;

export function requirePreview(
  project: string,
  session: string,
  request: LineageRequest,
  value: Preview,
): Preview {
  const approval = value?.approval;
  const root = approval?.scope?.root;
  if (
    !validHash(value?.approvalSha256) ||
    root?.grantId !== request.authorizationId ||
    root.sessionId !== session ||
    (typeof root.source?.projectId === 'string'
      ? root.source.projectId
      : root.source?.projectId?.value) !== project ||
    approval.proposalId !== request.proposalId ||
    approval.proposalSha256 !== request.proposalSha256 ||
    approval.triageSha256 !== request.triageSha256 ||
    approval.triageRevision !== request.triageRevision ||
    approval.scope.maxAdmissions !== request.maxAdmissions ||
    (approval.scope.allowInScopeAdditionalConcerns ?? false) !==
      request.allowInScopeAdditionalConcerns ||
    !Array.isArray(root.allowedPaths) ||
    JSON.stringify([...root.allowedPaths].sort()) !== JSON.stringify([...request.paths].sort())
  )
    throw new Error('Preview does not match the selected authorization');
  return value;
}

// No retries for mutation: a lost response may follow a committed approval.
async function post<T>(
  project: string,
  session: string,
  suffix: '' | '/preview',
  body: object,
  signal: AbortSignal,
): Promise<T> {
  if (!validId(session)) throw new Error('Invalid session');
  const path = projectPath(project) + '/collaboration/' + session + '/lineage-repair' + suffix;
  const token = await sessionToken();
  const response = await fetch(path, {
    method: 'POST',
    credentials: 'omit',
    cache: 'no-store',
    signal,
    headers: {
      Authorization: 'Bearer ' + token,
      'Content-Type': 'application/json',
      'X-CodingAssistant-Client': 'lineage-approval',
    },
    body: JSON.stringify(body),
  });
  if (!response.ok) throw new ApiError(response.status);
  return (await response.json()) as T;
}

export async function previewLineage(
  project: string,
  session: string,
  request: LineageRequest,
  signal: AbortSignal,
): Promise<Preview> {
  return requirePreview(
    project,
    session,
    request,
    await post<Preview>(project, session, '/preview', request, signal),
  );
}

export async function approveLineage(
  project: string,
  session: string,
  request: LineageRequest,
  preview: Preview,
  confirmation: string,
  signal: AbortSignal,
): Promise<LineageStatus> {
  requirePreview(project, session, request, preview);
  if (confirmation !== confirmationFor(preview.approvalSha256))
    throw new Error('Exact owner confirmation required');
  const result = await post<LineageStatus>(
    project,
    session,
    '',
    { ...request, approvalSha256: preview.approvalSha256, confirmation },
    signal,
  );
  requirePreview(project, session, request, result);
  if (
    result.approvalSha256 !== preview.approvalSha256 ||
    result.verified !== false ||
    result.executionEnabled !== false ||
    result.sourceWriteAuthorized !== false
  )
    throw new Error('Unconfirmed approval result');
  return result;
}
