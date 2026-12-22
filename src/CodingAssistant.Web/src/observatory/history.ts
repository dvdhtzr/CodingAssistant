import { operationalTrace, type ActivityEvent } from './observation.ts';

export interface HistoryEntry {
  invocationId: string;
  firstSequence: number;
  lastSequence: number;
  observationCount: number;
}
export interface HistoryPage {
  watermark: number;
  invocations: HistoryEntry[];
  nextBefore: number | null;
}
export interface HistoryDetail {
  watermark: number;
  events: ActivityEvent[];
  nextAfter: number | null;
}
const count = (v: unknown): v is number =>
  typeof v === 'number' && Number.isSafeInteger(v) && v >= 0;
const id = (v: unknown): v is string => typeof v === 'string' && /^[a-f0-9]{32}$/.test(v);

export function historyPage(
  raw: unknown,
  watermark: number | null,
  before: number | null,
  prefix: string,
): HistoryPage {
  const v = raw as HistoryPage;
  if (
    !v ||
    !count(v.watermark) ||
    (watermark !== null && v.watermark !== watermark) ||
    !Array.isArray(v.invocations) ||
    v.invocations.length > 25
  )
    throw new Error('Invalid history page');
  let last = before;
  const seen = new Set<string>();
  for (const row of v.invocations) {
    if (
      !row ||
      !id(row.invocationId) ||
      !row.invocationId.startsWith(prefix) ||
      seen.has(row.invocationId) ||
      !count(row.firstSequence) ||
      row.firstSequence === 0 ||
      !count(row.lastSequence) ||
      row.lastSequence < row.firstSequence ||
      row.lastSequence > v.watermark ||
      (last !== null && row.lastSequence >= last) ||
      !count(row.observationCount) ||
      row.observationCount === 0
    )
      throw new Error('Invalid history entry');
    last = row.lastSequence;
    seen.add(row.invocationId);
  }
  if (v.nextBefore !== null && (!v.invocations.length || v.nextBefore !== last))
    throw new Error('Invalid history cursor');
  return {
    watermark: v.watermark,
    invocations: v.invocations.map((row) => ({
      invocationId: row.invocationId,
      firstSequence: row.firstSequence,
      lastSequence: row.lastSequence,
      observationCount: row.observationCount,
    })),
    nextBefore: v.nextBefore,
  };
}

export function historyDetail(
  raw: unknown,
  invocationId: string,
  watermark: number,
  after: number,
): HistoryDetail {
  const v = raw as HistoryDetail;
  if (!v || v.watermark !== watermark || !Array.isArray(v.events) || v.events.length > 100)
    throw new Error('Invalid invocation page');
  let last = after;
  for (const event of v.events) {
    if (
      !event ||
      !count(event.sequence) ||
      event.sequence <= last ||
      event.sequence > watermark ||
      event.referenceId !== invocationId ||
      !operationalTrace(event)
    )
      throw new Error('Invalid invocation observation');
    last = event.sequence;
  }
  if (v.nextAfter !== null && (!v.events.length || v.nextAfter !== last))
    throw new Error('Invalid invocation cursor');
  return { watermark, events: v.events, nextAfter: v.nextAfter };
}
