export interface LiveRound {
  projectId: string;
  invocationId: string;
  leaseId: string;
  runId: string;
  workItemId: string;
  round: number;
  streaming: boolean;
  offset: number;
  coalesced: number;
  wireBytes: number;
  frames: number;
  contentCharacters: number;
  elapsedMilliseconds: number;
  state: 'Receiving' | 'TransportReceived' | 'Rejected' | 'Cancelled';
}

// Strict metadata projection, no provider-controlled strings or arbitrary response fields.
export function liveRounds(value: unknown, projectId: string): LiveRound[] {
  const id = (v: unknown): v is string => typeof v === 'string' && /^[a-f0-9]{32}$/.test(v);
  const count = (v: unknown, max = Number.MAX_SAFE_INTEGER): v is number =>
    typeof v === 'number' && Number.isSafeInteger(v) && v >= 0 && v <= max;
  if (!id(projectId) || !value || typeof value !== 'object')
    throw new Error('Invalid live readback');
  const rows = (value as { rounds?: unknown }).rounds;
  if (!Array.isArray(rows) || rows.length > 4) throw new Error('Invalid live readback');
  const leases = new Set<string>();
  return rows.map((row) => {
    if (
      !row ||
      typeof row !== 'object' ||
      row.projectId !== projectId ||
      !id(row.invocationId) ||
      !id(row.leaseId) ||
      !id(row.runId) ||
      leases.has(row.leaseId) ||
      typeof row.workItemId !== 'string' ||
      row.workItemId.length < 2 ||
      row.workItemId.length > 48 ||
      !/^[a-z][a-z0-9]*(?:-[a-z0-9]+)*$/.test(row.workItemId) ||
      !count(row.round, 5) ||
      row.round === 0 ||
      typeof row.streaming !== 'boolean' ||
      !count(row.offset) ||
      !count(row.coalesced, row.offset) ||
      !count(row.wireBytes, 2 * 1024 * 1024) ||
      !count(row.frames, 8192) ||
      !count(row.contentCharacters, 130_000) ||
      !count(row.elapsedMilliseconds) ||
      !['Receiving', 'TransportReceived', 'Rejected', 'Cancelled'].includes(row.state)
    )
      throw new Error('Invalid live round');
    leases.add(row.leaseId);
    return {
      projectId,
      invocationId: row.invocationId,
      leaseId: row.leaseId,
      runId: row.runId,
      workItemId: row.workItemId,
      round: row.round,
      streaming: row.streaming,
      offset: row.offset,
      coalesced: row.coalesced,
      wireBytes: row.wireBytes,
      frames: row.frames,
      contentCharacters: row.contentCharacters,
      elapsedMilliseconds: row.elapsedMilliseconds,
      state: row.state,
    };
  });
}
