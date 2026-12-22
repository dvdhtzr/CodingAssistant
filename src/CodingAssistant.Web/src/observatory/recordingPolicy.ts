import { ApiError, projectPath, sessionToken } from '../shared/api';

export type RecordingLevel = 'Operational' | 'Detailed' | 'FullProtocol';
export type QualifiedPolicy = {
  level: RecordingLevel;
  revision: number;
  canChange: boolean;
  canPurge: boolean;
  canAccessDiagnostics: boolean;
  keyReady?: boolean;
};
export type RecordingState = 'loading' | 'locked' | 'unavailable' | QualifiedPolicy;

export function recordingState(raw: unknown, projectId: string): RecordingState {
  if (!raw || typeof raw !== 'object') return 'unavailable';
  const value = raw as Record<string, unknown>;
  if (value.projectId !== projectId) return 'unavailable';
  if (
    value.revision === 0 &&
    value.level === 'Operational' &&
    value.protectedCaptureQualified === false &&
    value.protectedCaptureAvailable === false &&
    value.reason === 'SecurityQualificationPending'
  )
    return 'locked';
  if (
    value.protectedCaptureQualified !== true ||
    typeof value.revision !== 'number' ||
    !Number.isSafeInteger(value.revision) ||
    value.revision < 0
  )
    return 'unavailable';
  const canChange = value.policyControlAvailable === true;
  const canPurge = canChange && value.purgeAvailable === true;
  const canAccessDiagnostics = value.diagnosticAccessAvailable === true;
  const readiness =
    typeof value.protectedKeyReady === 'boolean' ? { keyReady: value.protectedKeyReady } : {};
  if (
    value.level === 'Operational' &&
    value.protectedCaptureAvailable === false &&
    value.reason === 'NoCurrentConsent'
  )
    return {
      level: 'Operational',
      revision: value.revision,
      canChange,
      canPurge,
      canAccessDiagnostics,
      ...readiness,
    };
  if (
    value.revision > 0 &&
    (value.level === 'Detailed' || value.level === 'FullProtocol') &&
    ((value.protectedCaptureAvailable === true &&
      ((value.reason === 'QualificationOnly' && value.protectedKeyReady === undefined) ||
        (value.reason === 'CurrentConsent' && value.protectedKeyReady === true))) ||
      (value.protectedCaptureAvailable === false &&
        value.reason === 'KeyUnavailable' &&
        value.protectedKeyReady === false))
  )
    return {
      level: value.level,
      revision: value.revision,
      canChange,
      canPurge,
      canAccessDiagnostics,
      ...readiness,
    };
  return 'unavailable';
}

export function confirmationFor(
  projectId: string,
  revision: number,
  level: RecordingLevel,
): string {
  return 'RECORD ' + projectId + ' ' + revision + ' ' + level;
}

// Dedicated fixed-path mutation, no automatic retry (the first write may have committed).
export async function changeRecording(
  projectId: string,
  current: QualifiedPolicy,
  level: RecordingLevel,
  confirmation: string,
  signal: AbortSignal,
): Promise<QualifiedPolicy> {
  if (!current.canChange || confirmation !== confirmationFor(projectId, current.revision, level))
    throw new Error('Explicit recording confirmation required');
  const path = projectPath(projectId) + '/observatory/recording';
  const token = await sessionToken();
  const response = await fetch(path, {
    method: 'PUT',
    headers: {
      Authorization: 'Bearer ' + token,
      'Content-Type': 'application/json',
      'X-CodingAssistant-Client': 'observatory-recording',
    },
    credentials: 'omit',
    cache: 'no-store',
    signal,
    body: JSON.stringify({ level, expectedRevision: current.revision, confirmation }),
  });
  if (!response.ok) throw new ApiError(response.status);
  const next = recordingState(await response.json(), projectId);
  if (
    typeof next !== 'object' ||
    !next.canChange ||
    next.level !== level ||
    next.revision !== current.revision + 1
  )
    throw new Error('Unconfirmed recording result');
  return next;
}

export function purgeConfirmation(projectId: string, revision: number): string {
  return 'PURGE ' + projectId + ' ' + revision;
}

export async function purgeDiagnostics(
  projectId: string,
  current: QualifiedPolicy,
  confirmation: string,
  signal: AbortSignal,
): Promise<{
  next: QualifiedPolicy;
  contentRemoved: number;
  metadataRemoved: number;
  hasMore: boolean;
}> {
  if (
    !current.canPurge ||
    current.level !== 'Operational' ||
    confirmation !== purgeConfirmation(projectId, current.revision)
  )
    throw new Error('Explicit purge confirmation required');
  const token = await sessionToken();
  const response = await fetch(projectPath(projectId) + '/observatory/recording/purge', {
    method: 'POST',
    headers: {
      Authorization: 'Bearer ' + token,
      'Content-Type': 'application/json',
      'X-CodingAssistant-Client': 'observatory-recording',
    },
    credentials: 'omit',
    cache: 'no-store',
    signal,
    body: JSON.stringify({ expectedRevision: current.revision, confirmation }),
  });
  if (!response.ok) throw new ApiError(response.status);
  const result = await response.json();
  if (
    !result ||
    result.projectId !== projectId ||
    result.revision !== current.revision + 1 ||
    !Number.isInteger(result.contentRemoved) ||
    result.contentRemoved < 0 ||
    result.contentRemoved > 64 ||
    !Number.isInteger(result.metadataRemoved) ||
    result.metadataRemoved < 0 ||
    result.metadataRemoved > 64 ||
    typeof result.hasMore !== 'boolean'
  )
    throw new Error('Unconfirmed purge result');
  return {
    next: { ...current, revision: result.revision },
    contentRemoved: result.contentRemoved,
    metadataRemoved: result.metadataRemoved,
    hasMore: result.hasMore,
  };
}
