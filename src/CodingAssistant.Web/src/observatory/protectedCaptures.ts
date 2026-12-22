// Protected DTOs are scoped to the exact selected project, invocation and consent revision.
export const hexId = (value: unknown): value is string =>
  typeof value === 'string' && /^[a-f0-9]{32}$/.test(value);
const classifications = [
  'Instructions',
  'Context',
  'Response',
  'AtlasArguments',
  'AtlasResult',
  'ProviderRequest',
  'ProviderResponse',
] as const;
type Classification = (typeof classifications)[number];
export type ProtectedLevel = 'Detailed' | 'FullProtocol';
export type CaptureMetadata = {
  captureId: string;
  invocationId: string;
  round: number;
  consultationOrdinal: number | null;
  policyRevision: number;
  level: ProtectedLevel;
  classification: Classification;
  createdUtc: string;
  expiresUtc: string;
  redacted: boolean;
  truncated: boolean;
  plaintextBytes: number;
};
export type CaptureList = { captures: CaptureMetadata[]; hasMore: boolean };
const object = (value: unknown): value is Record<string, unknown> =>
  value !== null && typeof value === 'object' && !Array.isArray(value);
const integer = (value: unknown): value is number =>
  typeof value === 'number' && Number.isSafeInteger(value);
const date = (value: unknown): value is string =>
  typeof value === 'string' && /(?:Z|\+00:00)$/.test(value) && Number.isFinite(Date.parse(value));
const fail = (): never => {
  throw new Error('Invalid protected capture readback');
};
const exact = (value: Record<string, unknown>, names: string[]) =>
  Object.keys(value).length === names.length && names.every((name) => Object.hasOwn(value, name));

export function metadata(
  raw: unknown,
  invocationId: string,
  revision: number,
  level: ProtectedLevel,
): CaptureMetadata {
  if (
    !object(raw) ||
    !exact(raw, [
      'captureId',
      'invocationId',
      'round',
      'consultationOrdinal',
      'policyRevision',
      'level',
      'classification',
      'createdUtc',
      'expiresUtc',
      'redacted',
      'truncated',
      'plaintextBytes',
    ])
  )
    return fail();
  const {
    captureId,
    round,
    consultationOrdinal,
    classification,
    createdUtc,
    expiresUtc,
    redacted,
    truncated,
    plaintextBytes,
  } = raw;
  if (
    !hexId(captureId) ||
    raw.invocationId !== invocationId ||
    raw.policyRevision !== revision ||
    raw.level !== level ||
    !integer(round) ||
    round < 1 ||
    round > 5 ||
    typeof classification !== 'string' ||
    !classifications.includes(classification as Classification) ||
    (level === 'Detailed' &&
      (classification === 'ProviderRequest' || classification === 'ProviderResponse')) ||
    (classification === 'AtlasArguments' || classification === 'AtlasResult'
      ? consultationOrdinal !== 1 && consultationOrdinal !== 2
      : consultationOrdinal !== null) ||
    !date(createdUtc) ||
    !date(expiresUtc) ||
    Date.parse(expiresUtc) <= Date.parse(createdUtc) ||
    Date.parse(expiresUtc) - Date.parse(createdUtc) > 7 * 86400_000 ||
    typeof redacted !== 'boolean' ||
    typeof truncated !== 'boolean' ||
    !integer(plaintextBytes) ||
    plaintextBytes < 1 ||
    plaintextBytes > 2 * 1024 * 1024
  )
    return fail();
  return {
    captureId,
    invocationId,
    round,
    consultationOrdinal: consultationOrdinal as number | null,
    policyRevision: revision,
    level,
    classification: classification as Classification,
    createdUtc,
    expiresUtc,
    redacted,
    truncated,
    plaintextBytes,
  };
}

export function protectedList(
  raw: unknown,
  projectId: string,
  invocationId: string,
  revision: number,
  level: ProtectedLevel,
): CaptureList {
  if (
    !object(raw) ||
    !exact(raw, ['projectId', 'invocationId', 'policyRevision', 'captures', 'hasMore']) ||
    raw.projectId !== projectId ||
    raw.invocationId !== invocationId ||
    raw.policyRevision !== revision ||
    !Array.isArray(raw.captures) ||
    raw.captures.length < 1 ||
    raw.captures.length > 50 ||
    typeof raw.hasMore !== 'boolean'
  )
    return fail();
  const captures = raw.captures.map((row) => metadata(row, invocationId, revision, level));
  if (new Set(captures.map((row) => row.captureId)).size !== captures.length) return fail();
  return { captures, hasMore: raw.hasMore };
}

export function protectedDetail(
  raw: unknown,
  projectId: string,
  selected: CaptureMetadata,
): string {
  if (
    !object(raw) ||
    !exact(raw, ['projectId', 'capture', 'content']) ||
    raw.projectId !== projectId ||
    !object(raw.content)
  )
    return fail();
  const actual = metadata(
    raw.capture,
    selected.invocationId,
    selected.policyRevision,
    selected.level,
  );
  if (
    Object.keys(selected).some(
      (key) => actual[key as keyof CaptureMetadata] !== selected[key as keyof CaptureMetadata],
    )
  )
    return fail();
  const compact = JSON.stringify(raw.content);
  if (new TextEncoder().encode(compact).length > 2 * 1024 * 1024) return fail();
  // This string is rendered only in a text node. Do not parse as HTML, execute,
  // persist or include in ordinary observation state.
  return compact.length <= 64 * 1024 ? JSON.stringify(raw.content, null, 2) : compact;
}
