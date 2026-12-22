import { ApiError, projectPath, sessionToken } from '../shared/api';
import {
  hexId,
  metadata,
  protectedDetail,
  type CaptureMetadata,
  type ProtectedLevel,
} from './protectedCaptures';

export type InventoryEntry = { capture: CaptureMetadata; metadataExpiresUtc: string };
export type Inventory = {
  projectId: string;
  invocationId: string;
  policyRevision: number;
  captures: InventoryEntry[];
  hasMore: boolean;
};

export function inventory(
  raw: unknown,
  projectId: string,
  invocationId: string,
  revision: number,
  level: ProtectedLevel,
): Inventory {
  if (!raw || typeof raw !== 'object') throw new Error('Invalid inventory');
  const value = raw as Record<string, unknown>;
  if (
    Object.keys(value).length !== 5 ||
    value.projectId !== projectId ||
    value.invocationId !== invocationId ||
    value.policyRevision !== revision ||
    !Array.isArray(value.captures) ||
    value.captures.length < 1 ||
    value.captures.length > 50 ||
    typeof value.hasMore !== 'boolean'
  )
    throw new Error('Invalid inventory');
  const captures = value.captures.map((row) => {
    if (!row || typeof row !== 'object' || Object.keys(row).length !== 2)
      throw new Error('Invalid inventory entry');
    const capture = metadata(row.capture, invocationId, revision, level);
    const expires = row.metadataExpiresUtc;
    if (
      typeof expires !== 'string' ||
      !/(?:Z|\+00:00)$/.test(expires) ||
      Date.parse(expires) - Date.parse(capture.createdUtc) !== 30 * 86400_000 ||
      Date.parse(expires) <= Date.now()
    )
      throw new Error('Invalid inventory expiry');
    return { capture, metadataExpiresUtc: expires };
  });
  if (new Set(captures.map((row) => row.capture.captureId)).size !== captures.length)
    throw new Error('Duplicate inventory');
  return { projectId, invocationId, policyRevision: revision, captures, hasMore: value.hasMore };
}

export function exportPhrase(
  projectId: string,
  invocationId: string,
  revision: number,
  captureId: string | null,
): string {
  return (
    'EXPORT ' +
    projectId +
    ' ' +
    invocationId +
    ' ' +
    revision +
    (captureId === null ? ' METADATA' : ' CONTENT ' + captureId)
  );
}

export async function exportDiagnostics(
  projectId: string,
  invocationId: string,
  revision: number,
  level: ProtectedLevel,
  selected: CaptureMetadata | null,
  confirmation: string,
  signal: AbortSignal,
): Promise<Blob> {
  const captureId = selected?.captureId ?? null;
  if (
    !hexId(invocationId) ||
    (captureId !== null && !hexId(captureId)) ||
    confirmation !== exportPhrase(projectId, invocationId, revision, captureId)
  )
    throw new Error('Explicit export confirmation required');
  const token = await sessionToken();
  const response = await fetch(
    projectPath(projectId) + '/observatory/invocations/' + invocationId + '/exports',
    {
      method: 'POST',
      credentials: 'omit',
      cache: 'no-store',
      signal,
      headers: {
        Authorization: 'Bearer ' + token,
        'Content-Type': 'application/json',
        'X-CodingAssistant-Client': 'observatory-recording',
      },
      body: JSON.stringify({
        revision,
        mode: selected ? 'Content' : 'Metadata',
        captureId,
        confirmation,
      }),
    },
  );
  if (!response.ok) throw new ApiError(response.status);
  // Bound the actual bytes, not merely the header. Never retry a possibly audited export.
  const reader = response.body?.getReader();
  if (!reader) throw new Error('Export unavailable');
  const chunks: Uint8Array<ArrayBuffer>[] = [];
  let length = 0;
  try {
    for (;;) {
      const result = await reader.read();
      if (result.done) break;
      length += result.value.byteLength;
      if (length > 4 * 1024 * 1024) throw new Error('Export exceeds limit');
      chunks.push(new Uint8Array(result.value));
    }
    const blob = new Blob(chunks, { type: 'application/json' });
    const raw: unknown = JSON.parse(await blob.text());
    if (selected) {
      protectedDetail(raw, projectId, selected);
      if (Date.parse(selected.expiresUtc) <= Date.now()) throw new Error('Capture expired');
    } else inventory(raw, projectId, invocationId, revision, level);
    if (signal.aborted) throw new Error('Export cancelled');
    return blob;
  } finally {
    await reader.cancel().catch(() => {});
    reader.releaseLock();
  }
}
